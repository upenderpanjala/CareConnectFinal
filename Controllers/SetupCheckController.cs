using System.Net;
using System.Net.Sockets;
using CareConnect.Data;
using CareConnect.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CareConnect.Controllers
{
    public class SetupCheckRow
    {
        public string Area { get; set; } = "";
        public string Name { get; set; } = "";
        public bool Ok { get; set; }
        public string Detail { get; set; } = "";
    }

    /// <summary>Read-only "is everything connected?" page: database, listener ports and destinations for each active channel.</summary>
    [Authorize(Roles = "SuperAdmin,ClientAdmin")]
    public class SetupCheckController : Controller
    {
        private readonly AppDbContext _db;
        private readonly UserManager<ApplicationUser> _users;
        private readonly IConfiguration _cfg;

        public SetupCheckController(AppDbContext db, UserManager<ApplicationUser> users, IConfiguration cfg)
        { _db = db; _users = users; _cfg = cfg; }

        public async Task<IActionResult> Index()
        {
            ViewData["Title"] = "Setup check";
            var rows = new List<SetupCheckRow>();

            // 1. Database
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var ok = await _db.Database.CanConnectAsync(cts.Token);
                rows.Add(new SetupCheckRow { Area = "System", Name = "Database", Ok = ok, Detail = ok ? "Connected." : "Cannot connect. Check the connection string." });
            }
            catch (Exception)
            { rows.Add(new SetupCheckRow { Area = "System", Name = "Database", Ok = false, Detail = "Cannot connect. Check the connection string and that SQL Server is running." }); }

            // 2. Shared key ring (matters only when more than one node runs)
            var keyPath = _cfg["DataProtection:KeyPath"];
            rows.Add(new SetupCheckRow
            {
                Area = "System", Name = "Encryption key location",
                Ok = true,
                Detail = string.IsNullOrWhiteSpace(keyPath)
                    ? "Default (this server only). Fine for one server. Set DataProtection:KeyPath before adding a second node."
                    : (Directory.Exists(keyPath) ? "Shared folder is reachable." : "DataProtection:KeyPath is set but the folder does not exist.")
            });
            if (!string.IsNullOrWhiteSpace(keyPath) && !Directory.Exists(keyPath)) rows[^1].Ok = false;

            // 3. Channels
            var u = await _users.GetUserAsync(User);
            IQueryable<HL7Channel> q = _db.Channels;
            if (!User.IsInRole("SuperAdmin")) q = q.Where(c => c.ClientId == u!.ClientId);
            var channels = await q.Where(c => c.Status != ChannelStatus.Draft && c.Status != ChannelStatus.Disabled)
                                  .OrderBy(c => c.Name).Take(50).ToListAsync();
            if (channels.Count == 0)
                rows.Add(new SetupCheckRow { Area = "Channels", Name = "No active channels", Ok = false, Detail = "Create a channel and set it Active." });

            foreach (var c in channels)
            {
                if (c.SourceProtocol == TransportProtocol.MLLP)
                {
                    var (ok, why) = await TryConnectAsync("127.0.0.1", c.SourcePort);
                    rows.Add(new SetupCheckRow { Area = c.Name, Name = "Listener port " + c.SourcePort, Ok = ok,
                        Detail = ok ? "Listening." : "Nothing is listening. Is the channel running, and is the port free? (" + why + ")" });
                }
                if (c.SourceProtocol == TransportProtocol.FolderWatch)
                {
                    foreach (var (label, path, needWrite) in new[]
                    {
                        ("Inbound folder", c.InboundFolderPath, false),
                        ("Output folder", c.OutboundFolderPath, true),
                        ("Processed folder", c.ProcessedFolderPath, true),
                        ("Error folder", c.ErrorFolderPath, true),
                    })
                    {
                        if (string.IsNullOrWhiteSpace(path)) continue;
                        rows.Add(FolderRow(c.Name, label, path!, needWrite));
                    }
                }
                var dest = DestinationHostPort(c);
                if (dest != null)
                {
                    var (ok, why) = await TryConnectAsync(dest.Value.host, dest.Value.port);
                    rows.Add(new SetupCheckRow { Area = c.Name, Name = "Destination " + dest.Value.host + ":" + dest.Value.port, Ok = ok,
                        Detail = ok ? "Reachable." : "Cannot connect. Check the address, firewall and that the receiver is up. (" + why + ")" });
                }
            }
            return View(rows);
        }

        // Checks the folder exists and can be read (and written, when the engine writes there). A test file is created and removed.
        private static SetupCheckRow FolderRow(string area, string label, string path, bool needWrite)
        {
            var row = new SetupCheckRow { Area = area, Name = label + " " + path };
            try
            {
                if (!Directory.Exists(path)) { row.Detail = "Folder does not exist."; return row; }
                _ = Directory.EnumerateFileSystemEntries(path).FirstOrDefault();
                if (needWrite)
                {
                    var probe = Path.Combine(path, ".cc-setupcheck-" + Guid.NewGuid().ToString("N") + ".tmp");
                    System.IO.File.WriteAllText(probe, "x");
                    System.IO.File.Delete(probe);
                }
                row.Ok = true; row.Detail = needWrite ? "Exists and is writable." : "Exists and is readable.";
            }
            catch (Exception) { row.Detail = needWrite ? "Folder exists but CareConnect cannot write to it." : "Folder exists but CareConnect cannot read it."; }
            return row;
        }

        private static (string host, int port)? DestinationHostPort(HL7Channel c)
        {
            var url = c.DestinationUrl?.Trim();
            if (string.IsNullOrEmpty(url)) return null;
            try
            {
                if (c.DestProtocol == TransportProtocol.MLLP)
                {
                    var i = url.LastIndexOf(':');
                    if (i <= 0 || !int.TryParse(url[(i + 1)..], out var p)) return null;
                    return (url[..i], p);
                }
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
                {
                    var port = uri.IsDefaultPort ? (uri.Scheme == "https" ? 443 : uri.Scheme == "sftp" ? 22 : 80) : uri.Port;
                    return (uri.Host, port);
                }
            }
            catch (Exception) { }
            return null;
        }

        // Only opens a TCP connection and sends nothing, so no message or credential leaves the server.
        private static async Task<(bool ok, string why)> TryConnectAsync(string host, int port)
        {
            try
            {
                var ips = await Dns.GetHostAddressesAsync(host);
                if (ips.Any(i => i.ToString() is "169.254.169.254" or "fd00:ec2::254"))
                    return (false, "address not allowed");
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(ips.First(), port, cts.Token);
                return (true, "");
            }
            catch (OperationCanceledException) { return (false, "timed out"); }
            catch (SocketException ex) { return (false, ex.SocketErrorCode.ToString()); }
            catch (Exception) { return (false, "lookup failed"); }
        }
    }
}
