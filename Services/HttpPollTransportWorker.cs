using CareConnect.Data;
using CareConnect.Models;
using Microsoft.EntityFrameworkCore;

namespace CareConnect.Services
{
    /// <summary>
    /// Source = HttpGet: every N seconds the engine does a GET on the client's URL, and each new
    /// response body is transformed and delivered like any other inbound message.
    /// Identical consecutive responses are ignored so an unchanged endpoint is not reprocessed.
    /// </summary>
    public class HttpPollTransportWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<HttpPollTransportWorker> _log;
        private readonly IConfiguration _cfg;
        private readonly IHttpClientFactory _http;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<int, DateTime> _next = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<int, Task> _running = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<int, string> _lastHash = new();

        public HttpPollTransportWorker(IServiceScopeFactory scopes, ILogger<HttpPollTransportWorker> log,
            IConfiguration cfg, IHttpClientFactory http)
        { _scopes = scopes; _log = log; _cfg = cfg; _http = http; }

        protected override async Task ExecuteAsync(CancellationToken ct)
        {
            if (!TransportSwitches.IsEnabled(_cfg, "Http")) { _log.LogInformation("HttpPollTransportWorker disabled (Transports:Http:Enabled=false)."); return; }
            while (!ct.IsCancellationRequested)
            {
                try { await SweepAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogError(ex, "HttpPollTransportWorker sweep failed."); }
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }

        private async Task SweepAsync(CancellationToken ct)
        {
            using var scope = _scopes.CreateScope();
            var db      = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var secrets = scope.ServiceProvider.GetRequiredService<SecretProtector>();
            var engine  = scope.ServiceProvider.GetRequiredService<RealTimeTransformationEngine>();

            var channels = await db.Channels.AsNoTracking()
                .Where(c => c.SourceProtocol == TransportProtocol.HttpGet && c.Status == ChannelStatus.Active && c.HttpSourceUrl != null)
                .ToListAsync(ct);

            foreach (var ch in channels)
            {
                if (ct.IsCancellationRequested) break;
                if (_next.TryGetValue(ch.Id, out var due) && DateTime.UtcNow < due) continue;
                if (_running.TryGetValue(ch.Id, out var prev) && !prev.IsCompleted) continue;
                _next[ch.Id] = DateTime.UtcNow.AddSeconds(Math.Max(1, ch.FolderPollIntervalSeconds));
                // Each HTTP-poll channel runs independently and in parallel, on its own scope.
                var one = ch;
                _running[one.Id] = Task.Run(async () =>
                {
                    try
                    {
                        using var s = _scopes.CreateScope();
                        await PollOneAsync(one, s.ServiceProvider.GetRequiredService<SecretProtector>(),
                                           s.ServiceProvider.GetRequiredService<RealTimeTransformationEngine>(), ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    { _log.LogError(ex, "HttpPoll: channel {Id} failed.", one.Id); }
                }, ct);
            }
        }

        private async Task PollOneAsync(HL7Channel ch, SecretProtector secrets, RealTimeTransformationEngine engine, CancellationToken ct)
        {
            if (!Uri.TryCreate(ch.HttpSourceUrl!.Trim(), UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            { _log.LogWarning("HttpPoll: channel {Id} has an invalid URL.", ch.Id); return; }
            var policy = ConnectorSecurity.CheckHttpDestination(_cfg, uri);
            if (policy != null) { _log.LogWarning("HttpPoll: channel {Id} blocked by security policy: {P}", ch.Id, policy); return; }

            try
            {
                var client = _http.CreateClient("CareConnectOutbound");
                using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                HttpDelivery.AddAuth(req, null, secrets.Unprotect(ch.SourceHttpAuthToken));
                using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                if (resp.StatusCode == System.Net.HttpStatusCode.NoContent || resp.StatusCode == System.Net.HttpStatusCode.NotFound) return;
                if (!resp.IsSuccessStatusCode) { _log.LogWarning("HttpPoll: channel {Id} got HTTP {Code} from {Host}.", ch.Id, (int)resp.StatusCode, uri.Host); return; }
                if (resp.Content.Headers.ContentLength > ConnectorSecurity.MaxFileBytes(_cfg))
                { _log.LogWarning("HttpPoll: channel {Id} response larger than the size limit; skipped.", ch.Id); return; }
                var body = await resp.Content.ReadAsStringAsync(ct);
                if (string.IsNullOrWhiteSpace(body)) return;
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(body)));
                if (_lastHash.TryGetValue(ch.Id, out var prev) && prev == hash) return;
                var result = await engine.TransformAsync(ch.Id, body, ch.OutputFormat.ToString());
                if (result.Success) _lastHash[ch.Id] = hash;
                else _log.LogWarning("HttpPoll: channel {Id} transform failed: {E}", ch.Id, result.ErrorMessage);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning("HttpPoll: channel {Id} could not read {Host}: {M}", ch.Id, uri.Host, ex.Message);
            }
        }
    }
}
