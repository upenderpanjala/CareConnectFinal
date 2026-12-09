using CareConnect.Models;
using Microsoft.Extensions.Configuration;

namespace CareConnect.Services
{
    /// <summary>
    /// Reads appsettings "Transports:{Name}:Enabled" (default true when missing),
    /// so a deployment can choose which inbound transports run.
    /// Names: Mllp, Sftp, Folder, Http.
    /// </summary>
    public static class TransportSwitches
    {
        public static bool IsEnabled(IConfiguration cfg, string name) =>
            !bool.TryParse(cfg[$"Transports:{name}:Enabled"], out var on) || on;

        public static string NameFor(TransportProtocol p) => p switch
        {
            TransportProtocol.MLLP        => "Mllp",
            TransportProtocol.Sftp        => "Sftp",
            TransportProtocol.FolderWatch => "Folder",
            TransportProtocol.HttpPost    => "Http",
            TransportProtocol.HttpGet     => "Http",
            _                             => ""
        };

        /// <summary>Null when allowed, otherwise a user-facing message.</summary>
        public static string? CheckSource(IConfiguration cfg, TransportProtocol p)
        {
            var n = NameFor(p);
            return n != "" && !IsEnabled(cfg, n)
                ? $"The {p} transport is turned off in appsettings (Transports:{n}:Enabled = false). Enable it there and restart, or choose another protocol."
                : null;
        }
    }
}
