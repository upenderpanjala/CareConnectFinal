using CareConnect.Data;
using CareConnect.Models;
using Renci.SshNet;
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
    //  Uses the SSH.NET NuGet package (Renci.SshNet) for SFTP, with password
    //  or PEM private-key authentication. Each channel is polled at its own
    //  FolderPollIntervalSeconds (minimum 5 s).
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
            ILogger<SftpTransportWorker> log,
            Microsoft.Extensions.Configuration.IConfiguration config,
            SecretProtector secrets)
        {
            _secrets      = secrets;
            _cfg          = config;
            _scopeFactory = scopeFactory;
            _log          = log;
            _enabled      = TransportSwitches.IsEnabled(config, "Sftp");
        }

        private readonly bool _enabled;
        private readonly SecretProtector _secrets;
        private readonly Microsoft.Extensions.Configuration.IConfiguration _cfg;
        private readonly HashSet<string> _stuck = new();   // processed but could not be moved: do not run twice

        protected override async Task ExecuteAsync(CancellationToken ct)
        {
            if (!_enabled) { _log.LogInformation("SftpTransportWorker disabled (Transports:Sftp:Enabled=false)."); return; }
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

                await Task.Delay(TimeSpan.FromSeconds(5), ct);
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
                    .Where(c => c.SourceProtocol == TransportProtocol.Sftp &&
                                c.Status == ChannelStatus.Active &&
                                c.SftpHost != null)
                    .ToListAsync(ct);
            }

            foreach (var channel in channels)
            {
                if (ct.IsCancellationRequested) break;
                // Each SFTP channel polls independently and in parallel; a slow or unreachable server must not delay the others.
                if (_running.TryGetValue(channel.Id, out var prev) && !prev.IsCompleted) continue;
                var ch = channel;
                _running[ch.Id] = Task.Run(async () =>
                {
                    try { await ProcessSftpChannelAsync(ch, ct); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    { _log.LogError(ex, "SFTP channel {Id}: poll failed.", ch.Id); }
                }, ct);
            }
        }

        // ── Per-channel SFTP poll ─────────────────────────────────────────────

        private readonly System.Collections.Concurrent.ConcurrentDictionary<int, DateTime> _nextPoll = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<int, int>      _connFails = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<int, Task>     _running = new();

        private static int BackoffSeconds(HL7Channel c, int attempt)
        {
            int baseDelay = Math.Max(1, c.RetryDelaySeconds);
            int maxDelay  = Math.Max(baseDelay, c.MaxRetryDelaySeconds);
            return c.BackoffStrategy switch
            {
                BackoffStrategy.Fixed       => baseDelay,
                BackoffStrategy.Linear      => Math.Min(baseDelay * attempt, maxDelay),
                BackoffStrategy.Exponential => (int)Math.Min(baseDelay * Math.Pow(2, attempt - 1), maxDelay),
                _                           => baseDelay
            };
        }

        private async Task AuditAsync(HL7Channel channel, string action, string details, bool ok)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                db.AuditLogs.Add(new AuditLog
                {
                    ClientId = channel.ClientId,
                    UserName = "SftpTransportWorker",
                    Action   = action,
                    Resource = $"Channel {channel.Id} ({channel.Name})",
                    Details  = details.Length > 1000 ? details[..1000] : details,
                    Success  = ok,
                    Timestamp = DateTime.UtcNow
                });
                await db.SaveChangesAsync();
            }
            catch (Exception ex) { _log.LogError(ex, "SftpTransportWorker: could not write AuditLog."); }
        }

        private async Task LogFileAsync(HL7Channel channel, string fileName, string raw,
                                        bool ok, int attempts, long ms, string? err)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                db.MessageLogs.Add(new MessageLog
                {
                    ClientId        = channel.ClientId,
                    ChannelId       = channel.Id,
                    MessageId       = Path.GetFileNameWithoutExtension(fileName),
                    MessageType     = "SFTP",
                    TriggerEvent    = fileName.Length > 50 ? fileName[..50] : fileName,
                    SendingFacility = (channel.SftpHost ?? "Sftp").Length > 100 ? "Sftp" : (channel.SftpHost ?? "Sftp"),
                    Status          = ok ? MessageStatus.Delivered : MessageStatus.Failed,
                    RetryCount      = Math.Max(0, attempts - 1),
                    LatencyMs       = (int)ms,
                    ErrorMessage    = ok ? null : (err ?? "Transform failed — file moved to error folder"),
                    RawMessage      = ConnectorSecurity.RedactRaw(raw, channel.MaskPhiInLogs),
                    ReceivedAt      = DateTime.UtcNow,
                    DeliveredAt     = ok ? DateTime.UtcNow : null
                });
                await db.SaveChangesAsync();
            }
            catch (Exception ex) { _log.LogError(ex, "SftpTransportWorker: could not write MessageLog."); }
        }

        private async Task ProcessSftpChannelAsync(HL7Channel channel, CancellationToken ct)
        {
            if (_nextPoll.TryGetValue(channel.Id, out var due) && DateTime.UtcNow < due)
                return;
            var interval = Math.Max(5, channel.FolderPollIntervalSeconds);
            _nextPoll[channel.Id] = DateTime.UtcNow.AddSeconds(interval);

            var host     = channel.SftpHost!.Trim();
            var port     = channel.SftpPort > 0 ? channel.SftpPort : 22;
            var user     = string.IsNullOrWhiteSpace(channel.SftpUser) ? "anonymous" : channel.SftpUser!.Trim();
            var inPath   = string.IsNullOrWhiteSpace(channel.SftpInboundPath)   ? "/inbound"   : channel.SftpInboundPath!.Trim();
            var procPath = string.IsNullOrWhiteSpace(channel.SftpProcessedPath) ? "/processed" : channel.SftpProcessedPath!.Trim();
            var errPath  = string.IsNullOrWhiteSpace(channel.SftpErrorPath)     ? "/errors"    : channel.SftpErrorPath!.Trim();
            var outPath  = string.IsNullOrWhiteSpace(channel.SftpOutboundPath)  ? null         : channel.SftpOutboundPath!.Trim();

            _log.LogDebug("SftpTransportWorker: polling channel {Id} ({Name}) at {Host}:{Port}{Path}",
                channel.Id, channel.Name, host, port, inPath);

            var hostPolicy = ConnectorSecurity.CheckHost(host);
            if (hostPolicy != null)
            {
                _log.LogWarning("SftpTransportWorker: channel {Id} skipped - {Why}", channel.Id, hostPolicy);
                _nextPoll[channel.Id] = DateTime.UtcNow.AddMinutes(5);
                return;
            }

            try
            {
                using var client = CreateClient(channel, host, port, user);
                client.HostKeyReceived += (_, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(channel.SftpHostKey))
                    {
                        e.CanTrust = ConnectorSecurity.FingerprintMatches(channel.SftpHostKey, e.HostKey);
                        if (!e.CanTrust)
                            _log.LogError("SftpTransportWorker: channel {Id}: server host key {Fp} does NOT match the pinned fingerprint. Connection refused.",
                                channel.Id, ConnectorSecurity.Fingerprint(e.HostKey));
                    }
                };
                client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(15);
                client.Connect();

                if (_connFails.TryRemove(channel.Id, out _))
                    await AuditAsync(channel, "SFTP_RECONNECTED", $"Connected to {host}:{port} after earlier failures.", true);

                EnsureRemoteDir(client, procPath);
                EnsureRemoteDir(client, errPath);
                if (outPath != null) EnsureRemoteDir(client, outPath);

                var files = client.ListDirectory(inPath)
                    .Where(f => f.IsRegularFile && Extensions.Contains(Path.GetExtension(f.Name).ToLowerInvariant()))
                    .OrderBy(f => f.LastWriteTimeUtc)
                    .ToList();

                foreach (var f in files)
                {
                    if (ct.IsCancellationRequested) break;
                    var key = $"{channel.Id}|{f.FullName}|{f.LastWriteTimeUtc.Ticks}|{f.Length}";
                    if (_stuck.Contains(key)) continue;   // already delivered once, only the move failed
                    if (f.Length > ConnectorSecurity.MaxFileBytes(_cfg))
                    {
                        // Refuse oversized files (memory / denial-of-service protection): park in the error folder.
                        try { client.RenameFile(f.FullName, $"{errPath.TrimEnd('/')}/{Path.GetFileNameWithoutExtension(f.Name)}_TOOBIG_{DateTime.UtcNow:yyyyMMddHHmmss}{Path.GetExtension(f.Name)}"); }
                        catch { _stuck.Add(key); }
                        await AuditAsync(channel, "SFTP_FILE_REJECTED", $"{f.FullName} is {f.Length} bytes, over the {ConnectorSecurity.MaxFileBytes(_cfg)} byte limit.", false);
                        continue;
                    }
                    var moved = await ProcessSftpFileAsync(client, channel, f.FullName, f.Name, procPath, errPath, outPath, ct);
                    if (!moved)
                    {
                        if (_stuck.Count > 5000) _stuck.Clear();
                        _stuck.Add(key);
                    }
                }

                client.Disconnect();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogError(ex,
                    "SftpTransportWorker: error processing channel {Id} ({Name}) at {Host}:{Port}.",
                    channel.Id, channel.Name, host, port);

                var fails = _connFails.TryGetValue(channel.Id, out var n) ? n + 1 : 1;
                _connFails[channel.Id] = fails;
                var wait = Math.Max(interval, BackoffSeconds(channel, fails));
                _nextPoll[channel.Id] = DateTime.UtcNow.AddSeconds(wait);
                if (fails == 1 || fails % 10 == 0)   // avoid flooding the audit log
                    await AuditAsync(channel, "SFTP_POLL_FAILED",
                        $"{host}:{port} - {ex.GetType().Name}: {ex.Message} (failure #{fails}, next try in {wait}s)", false);
            }
        }

        private SftpClient CreateClient(HL7Channel channel, string host, int port, string user)
        {
            var methods  = new List<AuthenticationMethod>();
            var password = _secrets.Unprotect(channel.SftpPassword);

            var privateKey = _secrets.Unprotect(channel.SftpPrivateKey);
            if (!string.IsNullOrWhiteSpace(privateKey))
            {
                using var ms = new MemoryStream(Encoding.UTF8.GetBytes(privateKey));
                var key = string.IsNullOrEmpty(password)
                    ? new PrivateKeyFile(ms)
                    : new PrivateKeyFile(ms, password);   // password doubles as key passphrase
                methods.Add(new PrivateKeyAuthenticationMethod(user, key));
            }
            if (!string.IsNullOrEmpty(password))
                methods.Add(new PasswordAuthenticationMethod(user, password));

            if (methods.Count == 0)
                throw new InvalidOperationException("SFTP channel has neither a password nor a private key.");

            return new SftpClient(new Renci.SshNet.ConnectionInfo(host, port, user, methods.ToArray()));
        }

        // ── Download, transform, move ─────────────────────────────────────────

        private async Task<bool> ProcessSftpFileAsync(
            SftpClient client,
            HL7Channel channel,
            string     remotePath,
            string     fileName,
            string     procPath,
            string     errPath,
            string?    outPath,
            CancellationToken ct)
        {
            _log.LogInformation("SftpTransportWorker: processing remote file {Path} on channel {Id}.",
                remotePath, channel.Id);

            var sw = System.Diagnostics.Stopwatch.StartNew();

            string rawContent = string.Empty;
            bool   readOk     = false;
            for (int r = 1; r <= 3 && !readOk; r++)   // writer may still be uploading
            {
                try
                {
                    using var stream = client.OpenRead(remotePath);
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    rawContent = await reader.ReadToEndAsync(ct);
                    readOk = true;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.LogWarning(ex, "SftpTransportWorker: read attempt {N}/3 failed for {Path}.", r, remotePath);
                    if (r < 3) await Task.Delay(TimeSpan.FromSeconds(r), ct);
                }
            }
            if (!readOk)
            {
                await AuditAsync(channel, "SFTP_READ_FAILED", $"Could not read {remotePath}; left in inbound for next poll.", false);
                return true; // nothing was delivered: allow a retry next cycle
            }

            bool    success     = false;
            string? output      = null;
            string? errorMsg    = null;
            int     maxAttempts = Math.Max(1, channel.MaxRetries + 1);
            int     attempts    = 0;

            for (int attempt = 1; attempt <= maxAttempts && !ct.IsCancellationRequested; attempt++)
            {
                attempts = attempt;
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var engine      = scope.ServiceProvider.GetRequiredService<RealTimeTransformationEngine>();
                    var result      = await engine.TransformAsync(channel.Id, rawContent, channel.OutputFormat.ToString());
                    success  = result.Success;
                    output   = result.Output;
                    errorMsg = result.ErrorMessage;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.LogError(ex, "SftpTransportWorker: transform attempt {A} threw for {Path} on channel {Id}.", attempt, remotePath, channel.Id);
                    errorMsg = ex.Message;
                    success  = false;
                }

                if (success) break;
                if (attempt < maxAttempts)
                {
                    var delay = BackoffSeconds(channel, attempt);
                    _log.LogWarning("SftpTransportWorker: retry {A}/{Max} in {D}s for {Path}: {Err}",
                        attempt, channel.MaxRetries, delay, remotePath, errorMsg);
                    await Task.Delay(TimeSpan.FromSeconds(delay), ct);
                }
            }

            if (!success)
                _log.LogWarning("SftpTransportWorker: {Path} failed on channel {Id} after {N} attempt(s): {Err}",
                    remotePath, channel.Id, attempts, errorMsg);

            var baseName = Path.GetFileNameWithoutExtension(fileName);

            bool destHandlesFiles = !string.IsNullOrWhiteSpace(channel.DestinationUrl) &&
                (channel.DestProtocol == TransportProtocol.FolderWatch || channel.DestProtocol == TransportProtocol.Sftp);
            if (success && output != null && outPath != null && !destHandlesFiles)
            {
                try
                {
                    var outExt = channel.OutputFormat == OutputFormat.HL7v2  ? ".hl7"
                               : channel.OutputFormat == OutputFormat.FHIRR4 ? ".fhir.json"
                               : channel.OutputFormat == OutputFormat.JSON   ? ".json"
                               : channel.OutputFormat == OutputFormat.SQL    ? ".sql"
                               : ".out";
                    var outFile = $"{outPath.TrimEnd('/')}/{baseName}{outExt}";
                    client.WriteAllText(outFile, output, new UTF8Encoding(false));
                    _log.LogInformation("SftpTransportWorker: uploaded output to {Path}.", outFile);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.LogError(ex, "SftpTransportWorker: failed to upload output for {Path}.", remotePath);
                }
            }

            var destDir  = success ? procPath : errPath;
            var destPath = $"{destDir.TrimEnd('/')}/{baseName}_{DateTime.UtcNow:yyyyMMddHHmmss}{Path.GetExtension(fileName)}";
            bool moved = true;
            try
            {
                client.RenameFile(remotePath, destPath);
                _log.LogInformation("SftpTransportWorker: moved {Src} -> {Dest}.", remotePath, destPath);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogError(ex, "SftpTransportWorker: could not move {Path} to {Dest}.", remotePath, destPath);
                errorMsg = (errorMsg == null ? "" : errorMsg + "; ") + "could not move remote file: " + ex.Message;
                moved = false;
            }

            sw.Stop();
            await LogFileAsync(channel, fileName, rawContent, success, attempts, sw.ElapsedMilliseconds, errorMsg);
            await AuditAsync(channel, success ? "SFTP_FILE_PROCESSED" : "SFTP_FILE_FAILED",
                $"{remotePath} -> {destPath} ({attempts} attempt(s), {sw.ElapsedMilliseconds} ms)" +
                (success ? "" : $": {errorMsg}"), success);
            return moved;
        }

        // ── Helpers ───────────────────────────────────────────────────────────

        private static void EnsureRemoteDir(SftpClient client, string path)
        {
            try
            {
                if (!client.Exists(path))
                    client.CreateDirectory(path);
            }
            catch { /* ignore if mkdir fails (permissions etc.) */ }
        }
    }
}
