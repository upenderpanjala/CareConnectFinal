using Renci.SshNet;
using System.Text;

namespace CareConnect.Services
{
    /// <summary>
    /// Destination connector for files: writes the transformed message to a folder
    /// (local drive such as D:\..., or a network share) or uploads it over SFTP.
    /// Files are written under a temporary name and renamed when complete, so a
    /// receiving system that watches the folder never reads a half-written file.
    /// </summary>
    public static class OutboundFileWriter
    {
        public sealed record WriteResult(bool Ok, string Detail);

        public static string ExtFor(string outputFormat) => outputFormat switch
        {
            "HL7v2" or "HL7_V2" => ".hl7",
            "FHIRR4"            => ".fhir.json",
            "JSON"              => ".json",
            "SQL"               => ".sql",
            "XML"               => ".xml",
            _                   => ".out"
        };

        public static string FileName(string? messageType, string outputFormat)
        {
            var t = new string((messageType ?? "msg").Where(char.IsLetterOrDigit).ToArray());
            if (t.Length == 0) t = "msg";
            return $"{t}_{DateTime.UtcNow:yyyyMMddHHmmssfff}_{Guid.NewGuid().ToString("N")[..6]}{ExtFor(outputFormat)}";
        }

        // ── Folder ───────────────────────────────────────────────────────────
        public static async Task<WriteResult> WriteFolderAsync(string folder, string fileName, string content, CancellationToken ct = default)
        {
            try
            {
                var dir = folder.Trim();
                if (!Path.IsPathFullyQualified(dir))
                    return new WriteResult(false, "Destination folder must be a full path such as D:\\CareConnectSFTP\\outbound.");

                Directory.CreateDirectory(dir);
                var finalPath = Path.Combine(dir, Path.GetFileName(fileName));   // GetFileName blocks ..\ tricks
                var tmpPath   = finalPath + ".tmp";
                await File.WriteAllTextAsync(tmpPath, content, new UTF8Encoding(false), ct);
                File.Move(tmpPath, finalPath, overwrite: false);
                return new WriteResult(true, finalPath);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return new WriteResult(false, $"{ex.GetType().Name}: {ex.Message}");
            }
        }

        // ── SFTP ─────────────────────────────────────────────────────────────
        // url: sftp://host[:port]/remote/folder
        public static async Task<WriteResult> WriteSftpAsync(
            string url, string? user, string? password, string fileName, string content,
            string? expectedHostKey = null, CancellationToken ct = default)
        {
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) ||
                !u.Scheme.Equals("sftp", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(u.Host))
                return new WriteResult(false, "SFTP destination must look like sftp://host[:port]/remote/folder.");
            if (string.IsNullOrWhiteSpace(user))
                return new WriteResult(false, "SFTP destination needs a username.");

            var port = u.Port > 0 ? u.Port : 22;
            var dir  = Uri.UnescapeDataString(u.AbsolutePath).TrimEnd('/');
            if (dir.Length == 0) dir = "/";

            try
            {
                return await Task.Run(() =>
                {
                    var info = new Renci.SshNet.ConnectionInfo(u.Host, port, user.Trim(),
                        new PasswordAuthenticationMethod(user.Trim(), password ?? ""))
                    { Timeout = TimeSpan.FromSeconds(15) };

                    using var client = new SftpClient(info);
                    client.HostKeyReceived += (_, e) =>
                    {
                        if (!string.IsNullOrWhiteSpace(expectedHostKey))
                            e.CanTrust = ConnectorSecurity.FingerprintMatches(expectedHostKey, e.HostKey);
                    };
                    client.Connect();

                    if (dir != "/" && !client.Exists(dir)) client.CreateDirectory(dir);

                    var finalPath = (dir == "/" ? "" : dir) + "/" + Path.GetFileName(fileName);
                    var tmpPath   = finalPath + ".tmp";
                    client.WriteAllText(tmpPath, content, new UTF8Encoding(false));
                    client.RenameFile(tmpPath, finalPath);
                    client.Disconnect();
                    return new WriteResult(true, $"{u.Host}:{port}{finalPath}");
                }, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return new WriteResult(false, $"{ex.GetType().Name}: {ex.Message}");
            }
        }
    }
}
