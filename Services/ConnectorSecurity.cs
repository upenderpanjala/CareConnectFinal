using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;

namespace CareConnect.Services
{
    /// <summary>
    /// Shared security checks for source and destination connectors.
    /// appsettings "Security" section:
    ///   AllowedFolderRoots          – folder connectors may only use paths under these roots
    ///                                 (empty/missing = unrestricted; set it in production)
    ///   RequireEncryptedPublicTransport – refuse unencrypted http:// / plain MLLP to public hosts
    ///                                 (default false = allowed, with a logged warning)
    ///   MaxInboundFileBytes          – largest file a folder/SFTP source will read (default 10 MB)
    /// </summary>
    public static class ConnectorSecurity
    {
        public const long DefaultMaxFileBytes = 10L * 1024 * 1024;

        public static long MaxFileBytes(IConfiguration cfg) =>
            long.TryParse(cfg["Security:MaxInboundFileBytes"], out var n) && n > 0 ? n : DefaultMaxFileBytes;

        // ── Folders ──────────────────────────────────────────────────────────
        /// <summary>Normalizes the path and checks it is inside an allowed root. Returns an error or null.</summary>
        public static string? CheckFolder(IConfiguration cfg, string? path, out string normalized)
        {
            normalized = path?.Trim() ?? "";
            if (normalized.Length == 0) return "Folder path is empty.";
            if (normalized.Contains('\0')) return "Folder path contains invalid characters.";
            if (!Path.IsPathFullyQualified(normalized)) return "Folder must be a full path such as C:\\HL7\\inbound.";

            try { normalized = Path.GetFullPath(normalized); }   // resolves ..\ segments
            catch (Exception ex) { return "Invalid folder path: " + ex.Message; }

            var roots = cfg.GetSection("Security:AllowedFolderRoots").Get<string[]>() ?? Array.Empty<string>();
            roots = roots.Where(r => !string.IsNullOrWhiteSpace(r)).ToArray();
            if (roots.Length == 0) return null;   // not configured -> unrestricted

            var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            foreach (var r in roots)
            {
                string root;
                try { root = Path.GetFullPath(r.Trim()); } catch { continue; }
                var withSep = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
                var candidate = normalized.EndsWith(Path.DirectorySeparatorChar) ? normalized : normalized + Path.DirectorySeparatorChar;
                if (candidate.StartsWith(withSep, cmp)) return null;
            }
            return "Folder is outside the allowed locations (Security:AllowedFolderRoots): " + string.Join(", ", roots);
        }

        // ── Hosts ────────────────────────────────────────────────────────────
        public static bool IsLoopbackOrPrivate(IPAddress ip)
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (IPAddress.IsLoopback(ip)) return true;
            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
                return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || (ip.GetAddressBytes()[0] & 0xFE) == 0xFC;  // fc00::/7
            var b = ip.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
        }

        /// <summary>Always-blocked targets (cloud metadata, link-local, unspecified, multicast).</summary>
        private static bool IsForbidden(IPAddress ip)
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return true;
            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
                return ip.IsIPv6LinkLocal || ip.IsIPv6Multicast;
            var b = ip.GetAddressBytes();
            return (b[0] == 169 && b[1] == 254) || b[0] >= 224;   // link-local/metadata, multicast+reserved
        }

        private static bool IsMetadata(IPAddress ip)
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            return ip.Equals(IPAddress.Parse("169.254.169.254")) || ip.Equals(IPAddress.Parse("fd00:ec2::254"));
        }

        /// <summary>Resolves the host and rejects forbidden targets. Returns an error or null.</summary>
        public static string? CheckHost(string? host)
        {
            if (string.IsNullOrWhiteSpace(host)) return "Host is empty.";
            host = host.Trim();
            try
            {
                var ips = IPAddress.TryParse(host, out var lit) ? new[] { lit } : Dns.GetHostAddresses(host);
                if (ips.Length == 0) return $"Host '{host}' could not be resolved.";
                // The cloud metadata address is never allowed, even next to normal addresses.
                if (ips.Any(IsMetadata)) return $"Host '{host}' points to a blocked address (cloud metadata service).";
                // A real server's name often also resolves to a link-local (fe80::) address of its own network
                // card. That alone must not block it: refuse only when no usable address is left.
                if (ips.All(IsForbidden)) return $"Host '{host}' points to a blocked address range (link-local / metadata / reserved).";
                return null;
            }
            catch (Exception ex) { return $"Host '{host}' could not be resolved: {ex.Message}"; }
        }

        /// <summary>True when the host is this machine or a private-network address.</summary>
        public static bool IsLocalOrPrivateHost(string host)
        {
            try
            {
                var ips = IPAddress.TryParse(host, out var lit) ? new[] { lit } : Dns.GetHostAddresses(host);
                return ips.Length > 0 && ips.All(IsLoopbackOrPrivate);
            }
            catch { return false; }
        }

        // ── Transport policy ────────────────────────────────────────────────
        /// <summary>
        /// Public hosts are allowed. Sending PHI unencrypted to one is only refused when the admin sets
        /// Security:RequireEncryptedPublicTransport=true; otherwise it is allowed with a logged warning.
        /// </summary>
        private static bool RequireEncrypted(IConfiguration cfg) =>
            bool.TryParse(cfg["Security:RequireEncryptedPublicTransport"], out var on) && on;

        /// <summary>Warning text when data would travel unencrypted to a public host, else null.</summary>
        public static string? PlainPublicWarning(string host, bool encrypted) =>
            !encrypted && !IsLocalOrPrivateHost(host)
                ? $"Data is sent UNENCRYPTED to public host '{host}'. Prefer TLS / https, or run the link over a VPN."
                : null;

        public static string? CheckHttpDestination(IConfiguration cfg, Uri uri)
        {
            var hostErr = CheckHost(uri.Host);
            if (hostErr != null) return hostErr;
            if (uri.Scheme != Uri.UriSchemeHttps && RequireEncrypted(cfg) && !IsLocalOrPrivateHost(uri.Host))
                return "Plain http:// to a public host is not allowed (Security:RequireEncryptedPublicTransport). Use https://.";
            return null;
        }

        /// <summary>Host part of "host:port" or "mllp://host:port" (empty when malformed).</summary>
        public static string HostOf(string address)
        {
            var a = address.Trim();
            if (a.StartsWith("mllp://", StringComparison.OrdinalIgnoreCase)) a = a[7..];
            var i = a.LastIndexOf(':');
            return i > 0 ? a[..i].Trim().Trim('[', ']') : "";
        }

        public static string? CheckMllpDestination(IConfiguration cfg, string host, bool useTls)
        {
            var hostErr = CheckHost(host);
            if (hostErr != null) return hostErr;
            if (!useTls && RequireEncrypted(cfg) && !IsLocalOrPrivateHost(host))
                return "MLLP to a public host without TLS is not allowed (Security:RequireEncryptedPublicTransport). Tick 'Send over TLS'.";
            return null;
        }

        // ── SFTP host key ───────────────────────────────────────────────────
        public static string Fingerprint(byte[] hostKey) => "SHA256:" + Convert.ToBase64String(SHA256.HashData(hostKey)).TrimEnd('=');

        public static bool FingerprintMatches(string expected, byte[] hostKey)
        {
            var e = expected.Trim();
            var actual = Fingerprint(hostKey);
            if (!e.StartsWith("SHA256:", StringComparison.OrdinalIgnoreCase)) e = "SHA256:" + e;
            return string.Equals(e.TrimEnd('='), actual, StringComparison.Ordinal);
        }

        // ── PHI in logs ─────────────────────────────────────────────────────
        /// <summary>
        /// Masks a PID-3 / MRN value for logs: keeps only the last 4 characters of the ID part
        /// ("MRN5010^^^FAC^MR" becomes "***5010"). Same format the engine uses for its audit rows.
        /// </summary>
        public static string MaskMrn(string? cx, bool maskPhi)
        {
            if (!maskPhi || string.IsNullOrEmpty(cx)) return cx ?? "";
            var id = cx.Split('^')[0];
            if (string.IsNullOrEmpty(id)) return "";
            return id.Length > 4 ? "***" + id[^4..] : "***";
        }

        /// <summary>
        /// Cuts a raw HL7 snippet to 500 chars for the audit log. When masking is on, the PID segment's
        /// identifier, name, birth date, address and phone fields are replaced before the cut.
        /// </summary>
        public static string RedactSnippet(string? raw, bool maskPhi)
        {
            raw ??= "";
            if (maskPhi)
            {
                var lines = raw.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
                for (int i = 0; i < lines.Length; i++)
                {
                    if (!lines[i].StartsWith("PID|", StringComparison.Ordinal)) continue;
                    var f = lines[i].Split('|');
                    if (f.Length > 3) f[3] = MaskMrn(f[3], true);
                    foreach (var idx in new[] { 5, 7, 11, 13, 14, 19 })
                        if (f.Length > idx && f[idx].Length > 0) f[idx] = "***";
                    lines[i] = string.Join("|", f);
                }
                raw = string.Join("\r", lines);
            }
            return raw.Length > 500 ? raw[..500] : raw;
        }

        /// <summary>When the channel masks PHI, keep only the MSH header line of a raw message.</summary>
        public static string RedactRaw(string raw, bool maskPhi)
        {
            if (!maskPhi) return raw.Length > 2000 ? raw[..2000] : raw;
            var msh = raw.Split('\r', '\n').FirstOrDefault(l => l.StartsWith("MSH", StringComparison.Ordinal));
            return (msh ?? "") + " [PHI withheld - masking enabled]";
        }
    }
}
