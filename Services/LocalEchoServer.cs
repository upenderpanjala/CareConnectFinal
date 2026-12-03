using System.Net;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CareConnect.Services;

/// <summary>
/// LocalEchoServer — a lightweight HTTP test listener on localhost:5999 (configurable).
///
/// Purpose:
///   Lets you test CareConnect delivery end-to-end without an external system.
///   Point a channel's Delivery URL to one of the endpoints below and the server
///   behaves exactly like a real target would — including intentional error responses
///   so you can verify that retry, dead-letter, and alert logic all work correctly.
///
/// Endpoints (all accept POST with any body):
///   POST /echo          — always returns 200 (simulates a healthy target)
///   POST /fail/400      — always returns 400 Bad Request
///   POST /fail/401      — always returns 401 Unauthorized
///   POST /fail/500      — always returns 500 Internal Server Error
///   POST /fail/503      — always returns 503 Service Unavailable
///   POST /flaky/{n}     — returns 500 on the first n calls, then 200 (tests retry)
///                         e.g. /flaky/2 → fails twice, succeeds on the 3rd attempt
///   POST /slow/{ms}     — waits {ms} milliseconds before responding 200 (tests timeout)
///   POST /random/{pct}  — returns 500 {pct}% of the time, 200 otherwise (chaos test)
///
///   GET  /health        — returns 200 "OK"
///   GET  /history       — JSON array of last 50 received calls (newest first)
///   GET  /              — this help page
///
/// Configuration (appsettings.Development.json):
///   "LocalEcho": { "Enabled": true, "Port": 5999 }
///
/// Enabled by default in Development and QA; set Enabled=false in Staging/Production.
/// </summary>
public class LocalEchoServer : BackgroundService
{
    private readonly ILogger<LocalEchoServer> _log;
    private readonly IConfiguration           _cfg;
    private HttpListener?                     _listener;

    // Tracks call counts per flaky path so /flaky/2 fails first 2 calls then succeeds
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _flakyCounts = new();

    // Last 50 received requests for /history
    private readonly System.Collections.Concurrent.ConcurrentQueue<EchoEntry> _history = new();

    public LocalEchoServer(ILogger<LocalEchoServer> log, IConfiguration cfg)
    {
        _log = log;
        _cfg = cfg;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        bool enabled = _cfg.GetValue<bool>("LocalEcho:Enabled", true);
        if (!enabled)
        {
            _log.LogInformation("LocalEchoServer: disabled (LocalEcho:Enabled=false).");
            return;
        }

        int port    = _cfg.GetValue<int>("LocalEcho:Port", 5999);
        string prefix = $"http://localhost:{port}/";

        _listener = new HttpListener();
        _listener.Prefixes.Add(prefix);

        try
        {
            _listener.Start();
            _log.LogInformation(
                "LocalEchoServer started on {Prefix} — test endpoints: /echo /fail/500 /flaky/2 /random/50",
                prefix);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex,
                "LocalEchoServer: could not bind to {Prefix}. " +
                "If port {Port} is already in use, change LocalEcho:Port in appsettings.Development.json.",
                prefix, port);
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync().WaitAsync(stoppingToken);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                if (!stoppingToken.IsCancellationRequested)
                    _log.LogWarning(ex, "LocalEchoServer: error accepting connection.");
                break;
            }

            _ = Task.Run(() => HandleAsync(ctx, stoppingToken), stoppingToken);
        }

        _listener?.Stop();
        _log.LogInformation("LocalEchoServer stopped.");
    }

    private async Task HandleAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        var req    = ctx.Request;
        var resp   = ctx.Response;
        var method = req.HttpMethod.ToUpperInvariant();
        var path   = req.Url?.AbsolutePath?.TrimEnd('/').ToLowerInvariant() ?? "";

        try
        {
            // ── GET / — help page ────────────────────────────────────────
            if (method == "GET" && (path == "" || path == "/"))
            {
                await WriteHtmlAsync(resp, 200, HelpPage(req.Url?.Port ?? 5999));
                return;
            }

            // ── GET /health ──────────────────────────────────────────────
            if (method == "GET" && path == "/health")
            {
                await WriteTextAsync(resp, 200, "OK");
                return;
            }

            // ── GET /history ─────────────────────────────────────────────
            if (method == "GET" && path == "/history")
            {
                var arr  = _history.ToArray().Reverse().Take(50);
                var json = System.Text.Json.JsonSerializer.Serialize(arr,
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                await WriteJsonAsync(resp, 200, json);
                return;
            }

            // ── All other methods — read body first ─────────────────────
            string body = "";
            using (var sr = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8))
                body = await sr.ReadToEndAsync(ct);

            var entry = new EchoEntry
            {
                ReceivedAt  = DateTime.UtcNow,
                Path        = path,
                Method      = method,
                ContentType = req.ContentType ?? "application/octet-stream",
                BodyLength  = body.Length,
                Preview     = body.Length <= 400 ? body : body[..400] + "…"
            };

            // Determine response status before logging (so entry.StatusReturned is correct)
            int statusCode  = 200;
            string statusMsg = "OK";

            // ── POST /echo — always 200 ──────────────────────────────────
            if (path == "/echo" || path == "")
            {
                statusCode = 200;
                statusMsg  = "Accepted";
            }
            // ── POST /fail/{code} — fixed error ──────────────────────────
            else if (path.StartsWith("/fail/"))
            {
                var codeStr = path["/fail/".Length..];
                statusCode  = int.TryParse(codeStr, out var c) ? c : 500;
                statusMsg   = statusCode switch {
                    400 => "Bad Request",
                    401 => "Unauthorized",
                    403 => "Forbidden",
                    404 => "Not Found",
                    500 => "Internal Server Error",
                    503 => "Service Unavailable",
                    _   => "Error"
                };
            }
            // ── POST /flaky/{n} — fail first n calls, then succeed ────────
            else if (path.StartsWith("/flaky/"))
            {
                var nStr     = path["/flaky/".Length..];
                int failTimes = int.TryParse(nStr, out var n) ? n : 1;
                int callCount = _flakyCounts.AddOrUpdate(path, 1, (_, old) => old + 1);
                if (callCount <= failTimes)
                {
                    statusCode = 503;
                    statusMsg  = $"Service Unavailable (flaky: call {callCount} of first {failTimes} failures)";
                }
                else
                {
                    statusCode = 200;
                    statusMsg  = $"OK (flaky: succeeded on call {callCount}, after {failTimes} failures)";
                }
            }
            // ── POST /slow/{ms} — delay then 200 ─────────────────────────
            else if (path.StartsWith("/slow/"))
            {
                var msStr  = path["/slow/".Length..];
                int delayMs = int.TryParse(msStr, out var ms) ? Math.Min(ms, 30_000) : 2000;
                await Task.Delay(delayMs, ct);
                statusCode = 200;
                statusMsg  = $"OK (delayed {delayMs} ms)";
            }
            // ── POST /random/{pct} — chaos: fail pct% of calls ───────────
            else if (path.StartsWith("/random/"))
            {
                var pctStr = path["/random/".Length..];
                int pct    = int.TryParse(pctStr, out var p) ? Math.Clamp(p, 0, 100) : 50;
                bool fail  = Random.Shared.Next(100) < pct;
                statusCode = fail ? 503 : 200;
                statusMsg  = fail
                    ? $"Service Unavailable (random {pct}% failure — this was a fail roll)"
                    : $"OK (random {pct}% failure — this was a success roll)";
            }
            else
            {
                // Unknown path — treat as echo
                statusCode = 200;
                statusMsg  = "OK (echo fallback)";
            }

            entry.StatusReturned = statusCode;
            RecordEntry(entry);

            _log.LogInformation(
                "LocalEchoServer: {Method} {Path} → {Status} | {Len} chars [{ContentType}]",
                method, path, statusCode, body.Length, entry.ContentType);

            // Build response body
            var responseJson = System.Text.Json.JsonSerializer.Serialize(new {
                status       = statusCode,
                statusMessage = statusMsg,
                echo          = statusCode == 200,
                receivedAt    = entry.ReceivedAt.ToString("O"),
                path,
                contentType  = entry.ContentType,
                bodyLength   = body.Length,
                body         = statusCode == 200 ? body : (string?)null
            }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });

            await WriteJsonAsync(resp, statusCode, responseJson);
        }
        catch (OperationCanceledException) { /* shutting down */ }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "LocalEchoServer: error handling {Method} {Path}", method, path);
            try { resp.StatusCode = 500; resp.Close(); } catch { /* best effort */ }
        }
    }

    private void RecordEntry(EchoEntry entry)
    {
        _history.Enqueue(entry);
        while (_history.Count > 50)
            _history.TryDequeue(out _);
    }

    // ── Response writers ─────────────────────────────────────────────────

    private static async Task WriteJsonAsync(HttpListenerResponse resp, int code, string json)
    {
        var buf = Encoding.UTF8.GetBytes(json);
        resp.StatusCode      = code;
        resp.ContentType     = "application/json; charset=utf-8";
        resp.ContentLength64 = buf.Length;
        await resp.OutputStream.WriteAsync(buf);
        resp.Close();
    }

    private static async Task WriteTextAsync(HttpListenerResponse resp, int code, string text)
    {
        var buf = Encoding.UTF8.GetBytes(text);
        resp.StatusCode      = code;
        resp.ContentType     = "text/plain; charset=utf-8";
        resp.ContentLength64 = buf.Length;
        await resp.OutputStream.WriteAsync(buf);
        resp.Close();
    }

    private static async Task WriteHtmlAsync(HttpListenerResponse resp, int code, string html)
    {
        var buf = Encoding.UTF8.GetBytes(html);
        resp.StatusCode      = code;
        resp.ContentType     = "text/html; charset=utf-8";
        resp.ContentLength64 = buf.Length;
        await resp.OutputStream.WriteAsync(buf);
        resp.Close();
    }

    // ── Help page ─────────────────────────────────────────────────────────

    private static string HelpPage(int port) =>
        """
<!DOCTYPE html>
<html lang="en">
<head><meta charset="utf-8"><title>CareConnect Local Test Server</title>
<style>
  body{font-family:sans-serif;max-width:720px;margin:40px auto;color:#1e293b;line-height:1.6}
  h1{color:#0f172a}h2{color:#334155;margin-top:2em;border-bottom:1px solid #e2e8f0;padding-bottom:4px}
  code,pre{background:#f1f5f9;border-radius:4px;font-family:monospace}
  code{padding:2px 6px}pre{padding:16px;overflow-x:auto}
  table{border-collapse:collapse;width:100%}
  th,td{text-align:left;padding:7px 12px;border-bottom:1px solid #e2e8f0}
  th{background:#f8fafc;font-weight:600}
  .g{color:#16a34a;font-weight:700}.r{color:#dc2626;font-weight:700}
</style>
</head>
<body>
<h1>CareConnect Local Test Server</h1>
<p>Running on <code>http://localhost:PORT/</code> — ready for end-to-end delivery testing.</p>

<h2>Endpoints</h2>
<table>
  <tr><th>POST URL</th><th>Response</th><th>Use for</th></tr>
  <tr><td><code>/echo</code></td><td class="g">200 OK</td><td>Basic delivery test — always succeeds</td></tr>
  <tr><td><code>/fail/400</code></td><td class="r">400 Bad Request</td><td>Test channel handles bad-payload errors</td></tr>
  <tr><td><code>/fail/401</code></td><td class="r">401 Unauthorized</td><td>Test channel handles auth errors</td></tr>
  <tr><td><code>/fail/500</code></td><td class="r">500 Server Error</td><td>Test channel marks message Failed</td></tr>
  <tr><td><code>/fail/503</code></td><td class="r">503 Unavailable</td><td>Test channel marks message Failed</td></tr>
  <tr><td><code>/flaky/2</code></td><td class="r">503 x 2</td><td>Fails first 2 calls, then 200 — tests retry logic</td></tr>
  <tr><td><code>/flaky/3</code></td><td class="r">503 x 3</td><td>Fails 3 times — combine with MaxRetries=3 for DeadLetter test</td></tr>
  <tr><td><code>/slow/3000</code></td><td class="g">200 (after 3 s)</td><td>Test timeout handling</td></tr>
  <tr><td><code>/random/50</code></td><td>50 / 50</td><td>Chaos test — random 50% failure rate</td></tr>
</table>

<h2>Demo setup</h2>
<pre>
1. In CareConnect, Channels, create or edit a channel.
2. Set Delivery URL to one of:
       http://localhost:PORT/echo            (always succeeds)
       http://localhost:PORT/fail/503        (always fails)
       http://localhost:PORT/flaky/2         (fails twice, then succeeds)
3. Set MaxRetries and Backoff as desired.
4. Send a test HL7 message.
5. Watch Monitoring — statuses update live.
6. Visit http://localhost:PORT/history to see every received payload.
</pre>

<h2>Test with curl (Windows PowerShell)</h2>
<pre>
# Always succeeds:
Invoke-WebRequest -Method POST -Uri http://localhost:PORT/echo `
  -ContentType "text/plain" -Body "MSH|^~\&|TEST|||"

# Always fails (503):
Invoke-WebRequest -Method POST -Uri http://localhost:PORT/fail/503
</pre>

<h2>Received history</h2>
<p>Last 50 deliveries: <a href="/history">http://localhost:PORT/history</a></p>
</body></html>
"""
        .Replace("PORT", port.ToString());

    public override async Task StopAsync(CancellationToken stoppingToken)
    {
        _listener?.Stop();
        await base.StopAsync(stoppingToken);
    }

    // ── Data model ────────────────────────────────────────────────────────

    private sealed class EchoEntry
    {
        public DateTime ReceivedAt    { get; init; }
        public string   Path          { get; init; } = "";
        public string   Method        { get; init; } = "";
        public string   ContentType   { get; init; } = "";
        public int      BodyLength    { get; init; }
        public string   Preview       { get; init; } = "";
        public int      StatusReturned { get; set; }
    }
}
