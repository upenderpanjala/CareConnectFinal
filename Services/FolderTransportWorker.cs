using CareConnect.Data;
using CareConnect.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CareConnect.Services
{
    // ─────────────────────────────────────────────────────────────────────────
    //  FolderTransportWorker
    //
    //  A background service that polls the InboundFolderPath of every channel
    //  whose SourceProtocol == FolderWatch.
    //
    //  Purpose (local / QA testing):
    //    • Drop a .hl7 or .xml file into the channel's inbound folder.
    //    • The engine transforms it and writes the result to OutboundFolderPath.
    //    • The original is moved to ProcessedFolderPath on success, or to
    //      ErrorFolderPath on failure.
    //
    //  Going to production:
    //    • Change SourceProtocol to MLLP and set SourcePort (or DestinationUrl
    //      for HTTP).  No code change is required — MllpWorkerService handles
    //      those channels automatically.
    // ─────────────────────────────────────────────────────────────────────────

    public class FolderTransportWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<FolderTransportWorker> _log;

        // Extension patterns the worker will pick up from inbound folders.
        private static readonly string[] _extensions = { "*.hl7", "*.xml", "*.txt", "*.json" };

        public FolderTransportWorker(
            IServiceScopeFactory scopeFactory,
            ILogger<FolderTransportWorker> log,
            Microsoft.Extensions.Configuration.IConfiguration config)
        {
            _scopeFactory = scopeFactory;
            _log = log;
            _enabled = TransportSwitches.IsEnabled(config, "Folder");
            _cfg = config;
        }

        private readonly bool _enabled;
        private readonly Microsoft.Extensions.Configuration.IConfiguration _cfg;

        protected override async Task ExecuteAsync(CancellationToken ct)
        {
            if (!_enabled) { _log.LogInformation("FolderTransportWorker disabled (Transports:Folder:Enabled=false)."); return; }
            _log.LogInformation("FolderTransportWorker started.");

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await ProcessAllFolderChannelsAsync(ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.LogError(ex, "Unhandled error in FolderTransportWorker loop.");
                }

                // Default global poll interval — each channel also has its own
                // FolderPollIntervalSeconds; the minimum across active channels
                // is used when all channels are checked in one sweep.
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }

            _log.LogInformation("FolderTransportWorker stopped.");
        }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<int, DateTime> _nextPoll = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<int, Task> _running = new();

        // ── Main sweep ───────────────────────────────────────────────────────

        private async Task ProcessAllFolderChannelsAsync(CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var engine = scope.ServiceProvider.GetRequiredService<RealTimeTransformationEngine>();

            // Load all active FolderWatch channels.
            var channels = await db.Channels
                .Include(c => c.Client)
                .Where(c =>
                    c.SourceProtocol == TransportProtocol.FolderWatch &&
                    c.Status == ChannelStatus.Active &&
                    c.InboundFolderPath != null)
                .ToListAsync(ct);

            foreach (var channel in channels)
            {
                if (ct.IsCancellationRequested) break;
                // Each channel runs on its own interval (client-configurable on the channel form).
                if (_nextPoll.TryGetValue(channel.Id, out var due) && DateTime.UtcNow < due) continue;
                // Every channel works independently and in parallel: one slow or failing channel (retries, big backlog)
                // must never hold up the folders of the others. A channel is not started again while its previous run is still going.
                if (_running.TryGetValue(channel.Id, out var prev) && !prev.IsCompleted) continue;
                _nextPoll[channel.Id] = DateTime.UtcNow.AddSeconds(Math.Max(1, channel.FolderPollIntervalSeconds));
                var chId = channel.Id;
                _running[chId] = Task.Run(async () =>
                {
                    try
                    {
                        using var chScope = _scopeFactory.CreateScope();   // own DbContext per channel (not thread-safe)
                        var chDb     = chScope.ServiceProvider.GetRequiredService<AppDbContext>();
                        var chEngine = chScope.ServiceProvider.GetRequiredService<RealTimeTransformationEngine>();
                        var ch = await chDb.Channels.Include(c => c.Client).FirstOrDefaultAsync(c => c.Id == chId, ct);
                        if (ch != null && ch.Status == ChannelStatus.Active)
                            await ProcessChannelFolderAsync(ch, chEngine, chDb, ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _log.LogError(ex, "Channel {Id}: folder processing failed.", chId);
                    }
                }, ct);
            }
        }

        // ── Per-channel folder processing ─────────────────────────────────────

        private async Task ProcessChannelFolderAsync(
            HL7Channel channel,
            RealTimeTransformationEngine engine,
            AppDbContext db,
            CancellationToken ct)
        {
            // Security: every folder this channel touches must be inside the allowed roots.
            foreach (var p in new[] { channel.InboundFolderPath, channel.OutboundFolderPath, channel.ProcessedFolderPath, channel.ErrorFolderPath })
            {
                if (string.IsNullOrWhiteSpace(p)) continue;
                var why = ConnectorSecurity.CheckFolder(_cfg, p, out _);
                if (why != null)
                {
                    _log.LogWarning("Channel {Id} ({Name}) skipped - folder {Path}: {Why}", channel.Id, channel.Name, p, why);
                    return;
                }
            }

            var inbound   = channel.InboundFolderPath!;
            var outbound  = EnsureDir(channel.OutboundFolderPath  ?? Path.Combine(inbound, "..", "outbound"));
            var processed = EnsureDir(channel.ProcessedFolderPath ?? Path.Combine(inbound, "..", "processed"));
            var errors    = EnsureDir(channel.ErrorFolderPath     ?? Path.Combine(inbound, "..", "errors"));

            if (!Directory.Exists(inbound))
            {
                _log.LogWarning(
                    "Channel {Id} ({Name}): inbound folder does not exist: {Path}",
                    channel.Id, channel.Name, inbound);
                return;
            }

            // Collect all matching files.
            var files = _extensions
                .SelectMany(ext => Directory.GetFiles(inbound, ext))
                .OrderBy(f => File.GetCreationTimeUtc(f))
                .ToList();

            foreach (var filePath in files)
            {
                if (ct.IsCancellationRequested) break;
                await ProcessFileAsync(filePath, channel, engine, db, outbound, processed, errors);
            }
        }

        // ── Per-file processing ───────────────────────────────────────────────

        private async Task ProcessFileAsync(
            string filePath,
            HL7Channel channel,
            RealTimeTransformationEngine engine,
            AppDbContext db,
            string outbound,
            string processed,
            string errors)
        {
            var fileName = Path.GetFileName(filePath);
            var sw = System.Diagnostics.Stopwatch.StartNew();

            _log.LogInformation(
                "Channel {Id} ({Name}): processing file {File}",
                channel.Id, channel.Name, fileName);

            try
            {
                if (new FileInfo(filePath).Length > ConnectorSecurity.MaxFileBytes(_cfg))
                {
                    _log.LogWarning("Channel {Id}: {File} exceeds the size limit and was moved to the error folder.", channel.Id, fileName);
                    File.Move(filePath, UniqueDestPath(errors, fileName), overwrite: true);
                    return;
                }
            }
            catch (Exception ex) { _log.LogError(ex, "Could not check/move oversized file {File}", filePath); return; }

            string rawContent;
            try
            {
                // Brief retry in case the writer hasn't finished yet.
                rawContent = await ReadWithRetryAsync(filePath);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Could not read {File}", filePath);
                return;  // leave file in inbound; try again next sweep
            }

            // BUG-030: Retry transform with configurable backoff strategy
            string outputText  = string.Empty;
            bool   success     = false;
            string? lastError  = null;
            int maxAttempts    = Math.Max(1, channel.MaxRetries + 1);

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                try
                {
                    var outputFmt = channel.OutputFormat.ToString();   // e.g. "FHIRR4","JSON","SQL","HL7v2"
                    var result    = await engine.TransformAsync(channel.Id, rawContent, outputFmt);
                    outputText    = result.Output ?? string.Empty;
                    success       = result.Success;
                    lastError     = result.ErrorMessage;
                    if (success) break;
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Channel {Id}: transform attempt {Attempt} threw for {File}",
                        channel.Id, attempt, fileName);
                    lastError = ex.Message;
                    success   = false;
                }

                // A duplicate (same MSH-10) will never succeed on retry, so do not wait through the backoff and block the other files/channels
                if (!success && lastError != null && lastError.StartsWith("Duplicate message", StringComparison.OrdinalIgnoreCase)) break;

                if (!success && attempt < maxAttempts)
                {
                    int baseDelay = Math.Max(1, channel.RetryDelaySeconds);
                    int maxDelay  = Math.Max(baseDelay, channel.MaxRetryDelaySeconds);
                    int delaySeconds = channel.BackoffStrategy switch
                    {
                        BackoffStrategy.Fixed       => baseDelay,
                        BackoffStrategy.Linear      => Math.Min(baseDelay * attempt, maxDelay),
                        BackoffStrategy.Exponential => (int)Math.Min(baseDelay * Math.Pow(2, attempt - 1), maxDelay),
                        _                           => baseDelay
                    };
                    _log.LogWarning(
                        "Channel {Id}: retry {Attempt}/{Max} in {Delay}s ({Strategy}) for {File}",
                        channel.Id, attempt, channel.MaxRetries, delaySeconds, channel.BackoffStrategy, fileName);
                    await Task.Delay(TimeSpan.FromSeconds(delaySeconds));
                }
            }

            if (!success)
                _log.LogWarning(
                    "Channel {Id}: transform failed after {Max} attempt(s) for {File}: {Err}",
                    channel.Id, maxAttempts, fileName, lastError);

            sw.Stop();

            // Write output file.
            bool destHandlesFiles = !string.IsNullOrWhiteSpace(channel.DestinationUrl) &&
                (channel.DestProtocol == TransportProtocol.FolderWatch || channel.DestProtocol == TransportProtocol.Sftp);
            if (success && !destHandlesFiles && !string.IsNullOrEmpty(outputText))
            {
                var outExt  = OutExtension(channel.OutputFormat);
                var outFile = Path.Combine(outbound, Path.GetFileNameWithoutExtension(fileName) + outExt);
                await File.WriteAllTextAsync(outFile, outputText);
                _log.LogInformation("Channel {Id}: wrote output to {Out}", channel.Id, outFile);
            }

            // Archive the original.
            var destDir  = success ? processed : errors;
            var destFile = UniqueDestPath(destDir, fileName);
            try
            {
                File.Move(filePath, destFile, overwrite: true);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Could not move {File} to {Dest}", filePath, destFile);
            }

            // Append a message-log entry so Monitoring shows folder traffic too.
            try
            {
                db.MessageLogs.Add(new MessageLog
                {
                    ClientId        = channel.ClientId,
                    ChannelId       = channel.Id,
                    MessageId       = Path.GetFileNameWithoutExtension(fileName),
                    MessageType     = "FOLDER",
                    TriggerEvent    = fileName,
                    SendingFacility = "LocalFolder",
                    Status          = success ? MessageStatus.Delivered : MessageStatus.Failed,
                    LatencyMs       = (int)sw.ElapsedMilliseconds,
                    ErrorMessage    = success ? null : "Transform failed — see ErrorFolderPath",
                    RawMessage      = ConnectorSecurity.RedactRaw(rawContent, channel.MaskPhiInLogs),
                    ReceivedAt      = DateTime.UtcNow,
                    DeliveredAt     = success ? DateTime.UtcNow : null
                });
                await db.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Channel {Id}: could not write MessageLog", channel.Id);
            }
        }

        // ── Helpers ───────────────────────────────────────────────────────────

        /// <summary>
        /// Reads a file with a short back-off in case it is still being written.
        /// </summary>
        private static async Task<string> ReadWithRetryAsync(string path, int maxAttempts = 3)
        {
            for (int i = 0; i < maxAttempts; i++)
            {
                try
                {
                    using var stream = new FileStream(
                        path,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read);
                    using var reader = new StreamReader(stream);
                    return await reader.ReadToEndAsync();
                }
                catch (IOException) when (i < maxAttempts - 1)
                {
                    await Task.Delay(200 * (i + 1));
                }
            }
            return await File.ReadAllTextAsync(path);  // last attempt, throws if still locked
        }

        /// <summary>
        /// Returns the appropriate output file extension for the configured output format.
        /// </summary>
        private static string OutExtension(OutputFormat fmt) => fmt switch
        {
            OutputFormat.FHIRR4 => ".fhir.json",
            OutputFormat.JSON   => ".json",
            OutputFormat.SQL    => ".sql",
            OutputFormat.HL7v2  => ".hl7",
            _                   => ".out"
        };

        /// <summary>
        /// Creates the directory if it does not exist and returns the canonical path.
        /// </summary>
        private static string EnsureDir(string path)
        {
            var full = Path.GetFullPath(path);
            Directory.CreateDirectory(full);
            return full;
        }

        /// <summary>
        /// Returns a path in destDir that does not already exist, appending a
        /// timestamp suffix when a file with the same name is present.
        /// </summary>
        private static string UniqueDestPath(string destDir, string fileName)
        {
            var candidate = Path.Combine(destDir, fileName);
            if (!File.Exists(candidate)) return candidate;

            var stem   = Path.GetFileNameWithoutExtension(fileName);
            var ext    = Path.GetExtension(fileName);
            var suffix = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
            return Path.Combine(destDir, $"{stem}_{suffix}{ext}");
        }
    }
}
