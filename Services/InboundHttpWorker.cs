using CareConnect.Data;
using CareConnect.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.Net;
using System.Text;

namespace CareConnect.Services
{
    // ─────────────────────────────────────────────────────────────────────────
    //  InboundHttpWorker  — DEF-20
    //
    //  A background service that listens for inbound HTTP POST messages on the
    //  source port of every Active channel whose SourceProtocol == HttpPost.
    //
    //  On receipt:
    //    • Reads the raw body (HL7 v2 or ProPM XML)
    //    • Routes it through RealTimeTransformationEngine.TransformAsync
    //    • Returns 200 OK with ACK on success, or 500 with error on failure
    //
    //  One HttpListener is created per channel; listeners are recycled when
    //  channel configuration changes (detected on each poll interval).
    // ─────────────────────────────────────────────────────────────────────────

    public class InboundHttpWorker : BackgroundService
    {
        private readonly IServiceScopeFactory        _scopeFactory;
        private readonly ILogger<InboundHttpWorker>  _log;
        private readonly InboundStorageOptions       _storageOpts;

        // channelId → (listener, port)
        private readonly Dictionary<int, (HttpListener Listener, int Port)> _listeners = new();
        // channelId → channel name (cached to avoid DB lookup in hot path)
        private readonly Dictionary<int, (string Name, int Port)> _channelMeta = new();
        // channelId → listen host the listener was started with (restart when it changes)
        private readonly Dictionary<int, string> _hosts = new();
        // channelId → active file-drop polling task (for channels in fallback mode)
        private readonly Dictionary<int, CancellationTokenSource> _filePollTokens = new();

        public InboundHttpWorker(
            IServiceScopeFactory            scopeFactory,
            ILogger<InboundHttpWorker>      log,
            IOptions<InboundStorageOptions> storageOptions,
            Microsoft.Extensions.Configuration.IConfiguration config)
        {
            _enabled = TransportSwitches.IsEnabled(config, "Http");
            _scopeFactory = scopeFactory;
            _log          = log;
            _storageOpts  = storageOptions.Value;
        }

        private readonly bool _enabled;

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_enabled) { _log.LogInformation("InboundHttpWorker disabled (Transports:Http:Enabled=false)."); return; }
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await ReconcileListenersAsync(stoppingToken);
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "InboundHttpWorker: error reconciling listeners");
                }
                await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
            }
            // Stop all listeners on shutdown
            foreach (var (listener, _) in _listeners.Values)
                try { listener.Stop(); listener.Close(); } catch { /* ignore */ }
            // Cancel all file-poll tasks
            foreach (var cts in _filePollTokens.Values)
                try { cts.Cancel(); cts.Dispose(); } catch { /* ignore */ }
        }

        private async Task ReconcileListenersAsync(CancellationToken ct)
        {
            List<HL7Channel> activeHttpChannels;
            using (var scope = _scopeFactory.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                activeHttpChannels = await db.Channels
                    .Where(c => c.SourceProtocol == TransportProtocol.HttpPost &&
                                c.Status == ChannelStatus.Active)
                    .ToListAsync(ct);
            }

            // Apply default port for any channel that has no port configured.
            // In production (IIS/cloud) the server routes traffic — SourcePort is
            // only needed by the local HttpListener.  When a client doesn't set a
            // port, we fall back to DefaultPort from appsettings (InboundStorage:DefaultPort).
            foreach (var ch in activeHttpChannels.Where(c => c.SourcePort <= 0))
            {
                ch.SourcePort = _storageOpts.DefaultPort;
                _log.LogInformation(
                    "InboundHttpWorker: channel {ChannelId} ({Name}) has no port configured — using default port {Port}",
                    ch.Id, ch.Name, ch.SourcePort);
            }

            var activeIds = activeHttpChannels.Select(c => c.Id).ToHashSet();

            // Stop listeners for channels that are no longer active / HTTP
            foreach (var id in _listeners.Keys.Where(k => !activeIds.Contains(k)).ToList())
            {
                try { _listeners[id].Listener.Stop(); _listeners[id].Listener.Close(); } catch { /* ignore */ }
                _listeners.Remove(id);
                _log.LogInformation("InboundHttpWorker: stopped listener for channel {ChannelId}", id);
            }
            // Cancel file-poll tasks for channels that are no longer active / HTTP
            foreach (var id in _filePollTokens.Keys.Where(k => !activeIds.Contains(k)).ToList())
            {
                try { _filePollTokens[id].Cancel(); _filePollTokens[id].Dispose(); } catch { /* ignore */ }
                _filePollTokens.Remove(id);
                _log.LogInformation("InboundHttpWorker: stopped file-poll for channel {ChannelId}", id);
            }

            // Start listeners for new channels
            foreach (var ch in activeHttpChannels)
            {
                if (_listeners.TryGetValue(ch.Id, out var existing))
                {
                    // If port changed, restart — also cancel any existing file-poll for this channel
                    if (existing.Port == ch.SourcePort && (_hosts.GetValueOrDefault(ch.Id) ?? "") == (ch.SourceHost?.Trim() ?? "")) continue;
                    try { existing.Listener.Stop(); existing.Listener.Close(); } catch { /* ignore */ }
                    _listeners.Remove(ch.Id);
                    if (_filePollTokens.TryGetValue(ch.Id, out var oldCts))
                    {
                        try { oldCts.Cancel(); oldCts.Dispose(); } catch { /* ignore */ }
                        _filePollTokens.Remove(ch.Id);
                    }
                }

                // Skip if already in file-poll mode for this channel (port hasn't changed)
                if (_filePollTokens.ContainsKey(ch.Id)) continue;

                try
                {
                    var listener = new HttpListener();
                    // Listen on the IP the client entered (private or public NIC).  Blank / a name such as
                    // "localhost" = loopback only.  0.0.0.0 = every interface.  Binding anything other than
                    // loopback needs administrator rights or a one-time "netsh http add urlacl" on Windows.
                    var hostIp = System.Net.IPAddress.TryParse((ch.SourceHost ?? "").Trim().Trim('[', ']'), out var ipp) ? ipp : System.Net.IPAddress.Loopback;
                    var hostTxt = hostIp.Equals(System.Net.IPAddress.Any) ? "+"
                                : hostIp.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? $"[{hostIp}]" : hostIp.ToString();
                    listener.Prefixes.Add($"http://{hostTxt}:{ch.SourcePort}/");
                    _hosts[ch.Id] = ch.SourceHost?.Trim() ?? "";
                    listener.Start();
                    _listeners[ch.Id]    = (listener, ch.SourcePort);
                    _channelMeta[ch.Id]  = (ch.Name, ch.SourcePort);
                    _log.LogInformation("InboundHttpWorker: listening on port {Port} for channel {ChannelId} ({Name})",
                        ch.SourcePort, ch.Id, ch.Name);

                    // Handle requests asynchronously
                    _ = HandleListenerAsync(listener, ch.Id, ct);
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "InboundHttpWorker: could not start listener on port {Port} for channel {ChannelId}",
                        ch.SourcePort, ch.Id);

                    // ── File-drop fallback ────────────────────────────────────────────────────
                    // If InboundStorage is enabled, start a polling task that watches a folder
                    // on disk instead of marking the channel as Error.  Drop any .hl7 file into
                    //   <BasePath>\<ChannelName>\
                    // and it will be transformed & delivered exactly as an HTTP POST would be.
                    if (_storageOpts.Enabled)
                    {
                        _log.LogInformation(
                            "InboundHttpWorker: port {Port} unavailable — starting file-drop mode for channel {ChannelId} ({Name}). " +
                            "Drop .hl7 files into: {DropPath}",
                            ch.SourcePort, ch.Id, ch.Name,
                            Path.Combine(_storageOpts.BasePath, ch.Name));

                        var pollCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        _filePollTokens[ch.Id] = pollCts;
                        _channelMeta[ch.Id]    = (ch.Name, ch.SourcePort);

                        // Fire-and-forget the polling loop (stays alive until channel stops or restarts)
                        _ = PollFilesAsync(ch.Id, ch.Name, pollCts.Token);
                    }
                    else
                    {
                        // File-drop disabled — fall back to Error status as before
                        try
                        {
                            using var errScope = _scopeFactory.CreateScope();
                            var errDb = errScope.ServiceProvider.GetRequiredService<AppDbContext>();
                            var errCh = await errDb.Channels.FindAsync(ch.Id);
                            if (errCh != null && errCh.Status == ChannelStatus.Active)
                            {
                                errCh.Status    = ChannelStatus.Error;
                                errCh.UpdatedAt = DateTime.UtcNow;
                                await errDb.SaveChangesAsync();
                            }
                        }
                        catch { /* best-effort */ }
                    }
                }
            }
        }

        // ─────────────────────────────────────────────────────────────────────────
        //  PollFilesAsync  — file-drop fallback polling loop
        //
        //  Watches  <BasePath>\<channelName>\  for files matching FileExtension.
        //  Each file found is read, run through the same transformation pipeline
        //  as an HTTP POST, then moved to a "Processed" or "Failed" sub-folder.
        // ─────────────────────────────────────────────────────────────────────────
        private async Task PollFilesAsync(int channelId, string channelName, CancellationToken ct)
        {
            var dropFolder      = Path.Combine(_storageOpts.BasePath, channelName);
            var processedFolder = Path.Combine(dropFolder, "Processed");
            var failedFolder    = Path.Combine(dropFolder, "Failed");
            var ext             = _storageOpts.FileExtension.TrimStart('.').ToLowerInvariant();
            var interval        = TimeSpan.FromSeconds(Math.Max(1, _storageOpts.PollIntervalSeconds));

            // Create all three folders on first run
            try
            {
                Directory.CreateDirectory(dropFolder);
                Directory.CreateDirectory(processedFolder);
                Directory.CreateDirectory(failedFolder);
                _log.LogInformation(
                    "InboundHttpWorker (file-drop): watching {DropFolder} for *.{Ext} every {Interval}s",
                    dropFolder, ext, _storageOpts.PollIntervalSeconds);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "InboundHttpWorker (file-drop): cannot create drop folder {DropFolder}", dropFolder);
                return;
            }

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    // Enumerate only files directly in the drop root (not Processed/Failed)
                    var files = Directory.GetFiles(dropFolder, $"*.{ext}", SearchOption.TopDirectoryOnly);
                    foreach (var filePath in files)
                    {
                        if (ct.IsCancellationRequested) break;
                        await ProcessDroppedFileAsync(filePath, channelId, processedFolder, failedFolder);
                    }
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    _log.LogWarning(ex, "InboundHttpWorker (file-drop): error scanning {DropFolder}", dropFolder);
                }

                try { await Task.Delay(interval, ct); }
                catch (TaskCanceledException) { break; }
            }

            _log.LogInformation("InboundHttpWorker (file-drop): stopped polling {DropFolder}", dropFolder);
        }

        private async Task ProcessDroppedFileAsync(
            string filePath, int channelId, string processedFolder, string failedFolder)
        {
            var fileName = Path.GetFileName(filePath);
            string body  = "";
            bool success = false;
            string error = "";

            try
            {
                // Brief retry loop — the sender may still be writing the file
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        body = await File.ReadAllTextAsync(filePath, Encoding.UTF8);
                        break;
                    }
                    catch (IOException) when (attempt < 2)
                    {
                        await Task.Delay(300);
                    }
                }

                if (string.IsNullOrWhiteSpace(body))
                {
                    _log.LogWarning("InboundHttpWorker (file-drop): empty file {FileName}, skipping", fileName);
                    MoveFile(filePath, failedFolder, fileName);
                    return;
                }

                using var scope  = _scopeFactory.CreateScope();
                var engine       = scope.ServiceProvider.GetRequiredService<RealTimeTransformationEngine>();
                var result       = await engine.TransformAsync(channelId, body);

                success = result.Success;
                error   = result.ErrorMessage ?? "";

                if (result.Success)
                {
                    _log.LogInformation(
                        "InboundHttpWorker (file-drop): processed {FileName} on channel {ChannelId}", fileName, channelId);
                    MoveFile(filePath, processedFolder, fileName);
                }
                else
                {
                    _log.LogWarning(
                        "InboundHttpWorker (file-drop): transform failed for {FileName} on channel {ChannelId}: {Error}",
                        fileName, channelId, error);
                    MoveFile(filePath, failedFolder, fileName);
                }
            }
            catch (Exception ex)
            {
                _log.LogError(ex,
                    "InboundHttpWorker (file-drop): unhandled error processing {FileName} on channel {ChannelId}",
                    fileName, channelId);
                try { MoveFile(filePath, failedFolder, fileName); } catch { /* best-effort */ }
            }
        }

        /// <summary>
        /// Moves a processed file to the target folder.
        /// If a file with the same name already exists in the target, a timestamp suffix is added.
        /// </summary>
        private static void MoveFile(string sourcePath, string targetFolder, string fileName)
        {
            var dest = Path.Combine(targetFolder, fileName);
            if (File.Exists(dest))
            {
                var ts   = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
                var name = Path.GetFileNameWithoutExtension(fileName);
                var ext  = Path.GetExtension(fileName);
                dest     = Path.Combine(targetFolder, $"{name}_{ts}{ext}");
            }
            File.Move(sourcePath, dest);
        }

        private async Task HandleListenerAsync(HttpListener listener, int channelId, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && listener.IsListening)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await listener.GetContextAsync();
                }
                catch (HttpListenerException)
                {
                    break; // Listener stopped
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                // Handle each request on a thread-pool thread to stay responsive
                _ = Task.Run(() => ProcessRequestAsync(ctx, channelId), ct);
            }
        }

        private static bool TokenOk(HttpListenerRequest req, string expected)
        {
            var given = req.Headers["X-API-Key"];
            if (string.IsNullOrEmpty(given))
            {
                var auth = req.Headers["Authorization"] ?? "";
                given = auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? auth[7..].Trim() : auth.Trim();
            }
            var a = Encoding.UTF8.GetBytes(given ?? ""); var b = Encoding.UTF8.GetBytes(expected.Trim());
            return a.Length == b.Length && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(a, b);
        }

        /// <summary>Reads the message from a raw body, a form field / query parameter, or an uploaded file.</summary>
        private static async Task<string> ReadMessageAsync(HttpListenerRequest req, string param)
        {
            var ctype = req.ContentType ?? "";
            if (ctype.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
            {
                var bm = System.Text.RegularExpressions.Regex.Match(ctype, "boundary=\"?([^\";]+)\"?", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!bm.Success) return "";
                using var ms = new MemoryStream();
                await req.InputStream.CopyToAsync(ms);
                var text = Encoding.UTF8.GetString(ms.ToArray());
                foreach (var part in text.Split("--" + bm.Groups[1].Value))
                {
                    var i = part.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    if (i < 0) continue;
                    var head = part[..i]; var content = part[(i + 4)..];
                    if (content.EndsWith("\r\n")) content = content[..^2];
                    if (head.Contains("filename=", StringComparison.OrdinalIgnoreCase) ||
                        System.Text.RegularExpressions.Regex.IsMatch(head, "name=\"" + System.Text.RegularExpressions.Regex.Escape(param) + "\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                        return content;
                }
                return "";
            }
            using var reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8);
            var raw = await reader.ReadToEndAsync();
            if (ctype.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
                return System.Web.HttpUtility.ParseQueryString(raw)[param] ?? "";
            if (string.IsNullOrWhiteSpace(raw))
            {
                var q = req.QueryString[param];
                if (!string.IsNullOrEmpty(q)) return q;
            }
            return raw;
        }

        private async Task ProcessRequestAsync(HttpListenerContext ctx, int channelId)
        {
            var req  = ctx.Request;
            var resp = ctx.Response;
            var sw   = Stopwatch.StartNew();
            string body       = "";
            string ackSent    = "";
            bool   success    = false;
            string errorMsg   = "";
            string transformed = "";
            string msgType    = "";
            string mrn        = "";
            string facility   = "";

            try
            {
                if (req.HttpMethod != "POST")
                {
                    resp.StatusCode = 405;
                    await WriteResponse(resp, "Method Not Allowed — send POST with HL7 v2 or ProPM XML (as the body, a form field, or an uploaded file).");
                    return;
                }

                // Access token (optional): senders must present it as "Authorization: Bearer <token>" or "X-API-Key: <token>".
                string? expectedToken; string paramName;
                using (var aScope = _scopeFactory.CreateScope())
                {
                    var adb = aScope.ServiceProvider.GetRequiredService<AppDbContext>();
                    var sec = aScope.ServiceProvider.GetRequiredService<SecretProtector>();
                    var cfgRow = await adb.Channels.AsNoTracking().Where(c => c.Id == channelId)
                        .Select(c => new { c.SourceHttpAuthToken, c.SourceHttpParamName }).FirstOrDefaultAsync();
                    expectedToken = sec.Unprotect(cfgRow?.SourceHttpAuthToken);
                    paramName = string.IsNullOrWhiteSpace(cfgRow?.SourceHttpParamName) ? "message" : cfgRow!.SourceHttpParamName!.Trim();
                }
                if (!string.IsNullOrEmpty(expectedToken) && !TokenOk(req, expectedToken))
                {
                    resp.StatusCode = 401;
                    resp.AddHeader("WWW-Authenticate", "Bearer");
                    await WriteResponse(resp, "Unauthorized — send the access token as 'Authorization: Bearer <token>' or 'X-API-Key: <token>'.");
                    return;
                }

                body = await ReadMessageAsync(req, paramName);

                if (string.IsNullOrWhiteSpace(body))
                {
                    resp.StatusCode = 400;
                    await WriteResponse(resp, "Empty body — send HL7 v2 or ProPM XML.");
                    return;
                }

                // ── Quick parse of key HL7 fields for the dashboard (best-effort) ──
                ExtractHL7Meta(body, out msgType, out mrn, out facility);

                using var scope = _scopeFactory.CreateScope();
                var engine = scope.ServiceProvider.GetRequiredService<RealTimeTransformationEngine>();

                var result = await engine.TransformAsync(channelId, body);
                success     = result.Success;
                transformed = result.Output ?? "";
                errorMsg    = result.ErrorMessage ?? "";

                if (result.Success)
                {
                    resp.StatusCode  = 200;
                    resp.ContentType = "text/plain";
                    // DEF-27: Return ACK to inbound sender
                    ackSent = !string.IsNullOrEmpty(result.Ack)
                        ? result.Ack
                        : result.Output ?? "OK";
                    await WriteResponse(resp, ackSent);
                }
                else
                {
                    // Issue-1: Return HL7 NACK (AE/AR) so MLLP/HTTP senders get a structured response
                    // instead of plain-text "Transform error:…" which causes the sender to keep retrying.
                    // result.Ack is populated by the engine for all failure paths (duplicates, order
                    // violations, unsupported types, parse errors).
                    resp.StatusCode  = 200;   // HL7 NACK is a valid message — HTTP 200, body = NACK
                    resp.ContentType = "text/plain";
                    ackSent = !string.IsNullOrEmpty(result.Ack)
                        ? result.Ack
                        : $"MSH|^~\\&|CareConnect|CareConnect|||{DateTime.UtcNow:yyyyMMddHHmmss}||ACK|{Guid.NewGuid():N}|P|2.5.1\rMSA|AE||{result.ErrorMessage}";
                    await WriteResponse(resp, ackSent);
                }
            }
            catch (Exception ex)
            {
                errorMsg = ex.Message;
                success  = false;
                _log.LogError(ex, "InboundHttpWorker: unhandled error processing request on channel {ChannelId}", channelId);
                try
                {
                    // Issue-1: Return HL7 NACK for unhandled exceptions too — HTTP 200 with AE NACK body
                    resp.StatusCode  = 200;
                    resp.ContentType = "text/plain";
                    ackSent = $"MSH|^~\\&|CareConnect|CareConnect|||{DateTime.UtcNow:yyyyMMddHHmmss}||ACK|{Guid.NewGuid():N}|P|2.5.1\rMSA|AE||{ex.Message.Replace("|","\\F\\").Replace("\r"," ").Replace("\n"," ")}";
                    await WriteResponse(resp, ackSent);
                }
                catch { /* ignore if response already sent */ }
            }
            finally
            {
                sw.Stop();

                // Live Test dashboard removed — no push needed.
            }
        }

        /// <summary>
        /// Best-effort extraction of MSH-9 (message type), PID-3 (MRN), MSH-4 (sending facility)
        /// from an HL7 v2 message.  Returns empty strings for any field that cannot be parsed.
        /// </summary>
        private static void ExtractHL7Meta(string raw, out string msgType, out string mrn, out string facility)
        {
            msgType  = "";
            mrn      = "";
            facility = "";
            try
            {
                // Normalise line endings
                var msg = raw.Replace("\r\n", "\r").Replace('\n', '\r');
                var segments = msg.Split('\r', StringSplitOptions.RemoveEmptyEntries);
                foreach (var seg in segments)
                {
                    if (seg.StartsWith("MSH", StringComparison.Ordinal))
                    {
                        char fs = seg.Length > 3 ? seg[3] : '|';
                        var fields = seg.Split(fs);
                        if (fields.Length > 8 && string.IsNullOrEmpty(msgType))
                        {
                            // MSH-9 may be "ADT^A01" or "ADT^A01^ADT_A01"
                            msgType = fields[8].Split('^')[0..Math.Min(2, fields[8].Split('^').Length)]
                                              .Aggregate((a, b) => $"{a}^{b}");
                        }
                        if (fields.Length > 3 && string.IsNullOrEmpty(facility))
                            facility = fields[3];  // MSH-4 sending facility
                    }
                    else if (seg.StartsWith("PID", StringComparison.Ordinal) && string.IsNullOrEmpty(mrn))
                    {
                        char fs = '|';
                        var fields = seg.Split(fs);
                        if (fields.Length > 3)
                        {
                            // PID-3 may be "MRN100245^^^RCH^MR" — take first component
                            mrn = fields[3].Split('^')[0];
                        }
                    }
                }
            }
            catch { /* non-critical — leave empty */ }
        }

        private static async Task WriteResponse(HttpListenerResponse resp, string body)
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            resp.ContentLength64 = bytes.Length;
            await resp.OutputStream.WriteAsync(bytes);
            resp.OutputStream.Close();
        }
    }
}
