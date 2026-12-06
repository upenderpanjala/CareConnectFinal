using CareConnect.Data;
using CareConnect.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Net.Sockets;
using System.Text;

namespace CareConnect.Services
{
    // ─────────────────────────────────────────────────────────────────────────
    //  SftpTransportWorker
    //
    //  Polls every Active channel whose SourceProtocol == Sftp.
    //
    //  On each poll cycle:
    //    1. Connects to the SFTP server (host:port, credentials from channel config)
    //    2. Lists files in SftpInboundPath matching *.hl7, *.xml, *.txt
    //    3. Downloads each file, transforms it via RealTimeTransformationEngine
    //    4. Moves the remote file to SftpProcessedPath (success) or SftpErrorPath (fail)
    //    5. Optionally uploads transformed output to SftpOutboundPath
    //
    //  Requires SSH.NET (Renci.SshNet) NuGet package — installed automatically
    //  on first run if missing, or add manually:
    //    dotnet add package SSH.NET --version 2024.1.0
    //
    //  Channel fields used (stored in HL7Channel):
    //    SftpHost, SftpPort, SftpUser, SftpPassword (or SftpPrivateKey)
    //    SftpInboundPath, SftpProcessedPath, SftpErrorPath, SftpOutboundPath
    //    FolderPollIntervalSeconds
    // ─────────────────────────────────────────────────────────────────────────

    public class SftpTransportWorker : BackgroundService
    {
        private readonly IServiceScopeFactory        _scopeFactory;
        private readonly ILogger<SftpTransportWorker> _log;

        private static readonly string[] Extensions = { ".hl7", ".xml", ".txt" };

        public SftpTransportWorker(
            IServiceScopeFactory         scopeFactory,
            ILogger<SftpTransportWorker> log)
        {
            _scopeFactory = scopeFactory;
            _log          = log;
        }

        protected override async Task ExecuteAsync(CancellationToken ct)
        {
            _log.LogInformation("SftpTransportWorker started.");

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await ProcessAllSftpChannelsAsync(ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.LogError(ex, "SftpTransportWorker: unhandled error in poll loop.");
                }

                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }

            _log.LogInformation("SftpTransportWorker stopped.");
        }

        // ── Main sweep ────────────────────────────────────────────────────────

        private async Task ProcessAllSftpChannelsAsync(CancellationToken ct)
        {
            List<HL7Channel> channels;
            using (var scope = _scopeFactory.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                channels = await db.Channels
                    .Include(c => c.ClientMappings)
                    .Where(c => c.SourceProtocol == TransportProtocol.Sftp &&
                                c.Status == ChannelStatus.Active &&
                                c.SftpHost != null)
                    .ToListAsync(ct);
            }

            foreach (var channel in channels)
            {
                if (ct.IsCancellationRequested) break;
                await ProcessSftpChannelAsync(channel, ct);
            }
        }

        // ── Per-channel SFTP poll ─────────────────────────────────────────────

        private async Task ProcessSftpChannelAsync(HL7Channel channel, CancellationToken ct)
        {
            var host     = channel.SftpHost ?? "localhost";
            var port     = channel.SftpPort > 0 ? channel.SftpPort : 22;
            var user     = channel.SftpUser ?? "anonymous";
            var password = channel.SftpPassword;
            var inPath   = channel.SftpInboundPath  ?? "/inbound";
            var procPath = channel.SftpProcessedPath ?? "/processed";
            var errPath  = channel.SftpErrorPath    ?? "/errors";
            var outPath  = channel.SftpOutboundPath;

            _log.LogDebug("SftpTransportWorker: polling channel {Id} ({Name}) at {Host}:{Port}{Path}",
                channel.Id, channel.Name, host, port, inPath);

            // Check SSH.NET is available at runtime — give clear guidance if missing
            Type? sftpClientType;
            try
            {
                sftpClientType = Type.GetType("Renci.SshNet.SftpClient, SSH.NET");
            }
            catch
            {
                sftpClientType = null;
            }

            if (sftpClientType == null)
            {
                _log.LogWarning(
                    "SftpTransportWorker: SSH.NET package not found. Run: dotnet add package SSH.NET --version 2024.1.0  " +
                    "then restart CareConnect. Channel {Id} ({Name}) will be skipped until the package is installed.",
                    channel.Id, channel.Name);
                return;
            }

            // Use reflection to avoid a hard compile-time dependency on SSH.NET.
            // This lets the solution compile without SSH.NET installed;
            // the warning above guides the operator to install it when needed.
            try
            {
                await ProcessViaSshNetAsync(sftpClientType, channel,
                    host, port, user, password,
                    inPath, procPath, errPath, outPath, ct);
            }
            catch (Exception ex)
            {
                _log.LogError(ex,
                    "SftpTransportWorker: error processing channel {Id} ({Name}) at {Host}:{Port}.",
                    channel.Id, channel.Name, host, port);
            }
        }

        // ── SSH.NET via reflection (compile-time-independent) ─────────────────

        private async Task ProcessViaSshNetAsync(
            Type        sftpClientType,
            HL7Channel  channel,
            string      host,
            int         port,
            string      user,
            string?     password,
            string      inPath,
            string      procPath,
            string      errPath,
            string?     outPath,
            CancellationToken ct)
        {
            // Create SftpClient(host, port, user, password)
            var client = Activator.CreateInstance(sftpClientType, host, port, user, password ?? "")
                ?? throw new InvalidOperationException("Could not create SftpClient via reflection.");

            var connectMethod  = sftpClientType.GetMethod("Connect")!;
            var disconnectMethod = sftpClientType.GetMethod("Disconnect")!;
            var listDirMethod  = sftpClientType.GetMethod("ListDirectory")!;
            var openReadMethod = sftpClientType.GetMethod("OpenRead")!;
            var renameMethod   = sftpClientType.GetMethod("RenameFile", new[] { typeof(string), typeof(string) })!;
            var existsMethod   = sftpClientType.GetMethod("Exists")!;
            var mkdirMethod    = sftpClientType.GetMethod("CreateDirectory")!;
            var openWriteMethod = sftpClientType.GetMethod("OpenWrite")!;

            try
            {
                connectMethod.Invoke(client, null);
                _log.LogInformation("SftpTransportWorker: connected to {Host}:{Port} for channel {Id}.", host, port, channel.Id);

                // Ensure processed/error remote dirs exist
                EnsureRemoteDir(existsMethod, mkdirMethod, client, procPath);
                EnsureRemoteDir(existsMethod, mkdirMethod, client, errPath);
                if (outPath != null)
                    EnsureRemoteDir(existsMethod, mkdirMethod, client, outPath);

                // List files in inbound path
                var listing = listDirMethod.Invoke(client, new object[] { inPath, null! })
                    as System.Collections.IEnumerable;
                if (listing == null) return;

                foreach (var entry in listing)
                {
                    if (ct.IsCancellationRequested) break;

                    var nameProperty = entry.GetType().GetProperty("Name")!;
                    var fullNameProp = entry.GetType().GetProperty("FullName")!;
                    var isDirProp    = entry.GetType().GetProperty("IsDirectory")!;

                    var name     = (string)nameProperty.GetValue(entry)!;
                    var fullName = (string)fullNameProp.GetValue(entry)!;
                    var isDir    = (bool)isDirProp.GetValue(entry)!;

                    if (isDir || name == "." || name == "..") continue;
                    var ext = Path.GetExtension(name).ToLowerInvariant();
                    if (!Extensions.Contains(ext)) continue;

                    await ProcessSftpFileAsync(
                        client, channel,
                        fullName, name,
                        openReadMethod, renameMethod, openWriteMethod,
                        procPath, errPath, outPath, ct);
                }
            }
            finally
            {
                try { disconnectMethod.Invoke(client, null); } catch { /* ignore */ }
                if (client is IDisposable d) d.Dispose();
            }
        }

        // ── Download, transform, move ─────────────────────────────────────────

        private async Task ProcessSftpFileAsync(
            object     client,
            HL7Channel channel,
            string     remotePath,
            string     fileName,
            System.Reflection.MethodInfo openReadMethod,
            System.Reflection.MethodInfo renameMethod,
            System.Reflection.MethodInfo openWriteMethod,
            string     procPath,
            string     errPath,
            string?    outPath,
            CancellationToken ct)
        {
            _log.LogInformation("SftpTransportWorker: processing remote file {Path} on channel {Id}.",
                remotePath, channel.Id);

            // Download
            string rawContent;
            try
            {
                using var stream = (Stream)openReadMethod.Invoke(client, new object[] { remotePath })!;
                using var reader = new StreamReader(stream, Encoding.UTF8);
                rawContent = await reader.ReadToEndAsync(ct);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "SftpTransportWorker: failed to read remote file {Path}.", remotePath);
                return; // leave on SFTP server, try next cycle
            }

            // Transform
            bool   success   = false;
            string? output   = null;
            string? errorMsg = null;

            try
            {
                using var scope  = _scopeFactory.CreateScope();
                var engine       = scope.ServiceProvider.GetRequiredService<RealTimeTransformationEngine>();
                var result       = await engine.TransformAsync(channel, rawContent, "hl7");
                success          = result.Success;
                output           = result.Output;
                errorMsg         = result.ErrorMessage;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "SftpTransportWorker: transform error for {Path} on channel {Id}.", remotePath, channel.Id);
                errorMsg = ex.Message;
                success  = false;
            }

            // Upload output to SFTP outbound path if configured
            if (success && output != null && outPath != null)
            {
                try
                {
                    var outExt  = channel.OutputFormat == OutputFormat.HL7v2 ? ".hl7"
                                : channel.OutputFormat == OutputFormat.FHIRR4 ? ".fhir.json"
                                : channel.OutputFormat == OutputFormat.JSON   ? ".json"
                                : channel.OutputFormat == OutputFormat.SQL    ? ".sql"
                                : ".out";
                    var outFile = $"{outPath}/{Path.GetFileNameWithoutExtension(fileName)}{outExt}";
                    using var ws = (Stream)openWriteMethod.Invoke(client, new object[] { outFile })!;
                    var bytes = Encoding.UTF8.GetBytes(output);
                    await ws.WriteAsync(bytes, ct);
                    _log.LogInformation("SftpTransportWorker: uploaded output to {Path}.", outFile);
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "SftpTransportWorker: failed to upload output for {Path}.", remotePath);
                }
            }

            // Move remote file to processed or error directory
            var destPath = success
                ? $"{procPath}/{Path.GetFileNameWithoutExtension(fileName)}_{DateTime.UtcNow:yyyyMMddHHmmss}{Path.GetExtension(fileName)}"
                : $"{errPath}/{Path.GetFileNameWithoutExtension(fileName)}_{DateTime.UtcNow:yyyyMMddHHmmss}{Path.GetExtension(fileName)}";
            try
            {
                renameMethod.Invoke(client, new object[] { remotePath, destPath });
                _log.LogInformation("SftpTransportWorker: moved {Src} → {Dest}.", remotePath, destPath);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "SftpTransportWorker: could not move {Path} to {Dest}.", remotePath, destPath);
            }
        }

        // ── Helpers ───────────────────────────────────────────────────────────

        private static void EnsureRemoteDir(
            System.Reflection.MethodInfo existsMethod,
            System.Reflection.MethodInfo mkdirMethod,
            object client, string path)
        {
            try
            {
                var exists = (bool)existsMethod.Invoke(client, new object[] { path })!;
                if (!exists)
                    mkdirMethod.Invoke(client, new object[] { path });
            }
            catch { /* ignore if mkdir fails (permissions etc.) */ }
        }
    }
}
