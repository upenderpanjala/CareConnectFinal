using CareConnect.Data;
using CareConnect.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CareConnect.Services;

/// <summary>
/// Background service that retries failed outbound deliveries according to each
/// channel's MaxRetries / RetryDelaySeconds / BackoffStrategy settings.
/// Runs every 10 seconds, picks up MessageLog rows with Status=Failed and
/// RetryCount less than the channel's MaxRetries, re-attempts delivery,
/// and either marks them Delivered or moves them to DeadLetter.
/// </summary>
public class MessageRetryWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<MessageRetryWorker> _log;
    private readonly IHttpClientFactory _httpFactory;

    // How often the worker polls for messages to retry
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);

    public MessageRetryWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<MessageRetryWorker> log,
        IHttpClientFactory httpFactory)
    {
        _scopeFactory = scopeFactory;
        _log          = log;
        _httpFactory  = httpFactory;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _log.LogInformation("MessageRetryWorker started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessRetryBatchAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "MessageRetryWorker: unhandled error in retry batch — will retry next cycle.");
            }

            await Task.Delay(PollInterval, stoppingToken);
        }

        _log.LogInformation("MessageRetryWorker stopped.");
    }

    private async Task ProcessRetryBatchAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // Find Failed messages that have not exceeded their channel's MaxRetries.
        // Join via ChannelId to get the channel's retry settings.
        // Only retry messages where ChannelId > 0 (not preview runs) and
        // the message has a non-empty MessageId (we need it to avoid re-logging as duplicate).
        var candidates = await db.MessageLogs
            .Where(m => m.Status == MessageStatus.Failed
                     && m.ChannelId > 0
                     && !string.IsNullOrEmpty(m.ErrorMessage)
                     // BUG-08-FIX: Skip non-retryable semantic failures — these will never succeed on retry.
                     // DUPLICATE: same MessageControlId already processed; REJECTED-*: channel disabled/blocked.
                     && m.TriggerEvent != "DUPLICATE"
                     && !m.TriggerEvent.StartsWith("REJECTED-")
                     && !m.TriggerEvent.StartsWith("BLOCKED-"))
            .Take(50)   // cap batch size to avoid overwhelming the outbound target
            .ToListAsync(ct);

        if (candidates.Count == 0) return;

        // Load channels for all candidate ChannelIds in one query
        var channelIds = candidates.Select(m => m.ChannelId).Distinct().ToList();
        var channels = await db.Channels
            .Where(c => channelIds.Contains(c.Id))
            .ToListAsync(ct);
        var channelMap = channels.ToDictionary(c => c.Id);

        foreach (var msg in candidates)
        {
            if (ct.IsCancellationRequested) break;
            if (!channelMap.TryGetValue(msg.ChannelId, out var channel)) continue;

            // Skip if channel is Inactive / Disabled / Error — don't retry into a broken channel
            if (channel.Status is ChannelStatus.Inactive or ChannelStatus.Disabled or ChannelStatus.Error)
                continue;

            // Skip if no destination URL or not an HTTP channel
            if (string.IsNullOrWhiteSpace(channel.DestinationUrl)) continue;
            if (channel.DestProtocol != TransportProtocol.HttpPost &&
                channel.DestProtocol != TransportProtocol.HttpGet) continue;

            int maxRetries = Math.Max(0, channel.MaxRetries);

            // Move to DeadLetter if already at or beyond max retries
            if (msg.RetryCount >= maxRetries)
            {
                msg.Status       = MessageStatus.DeadLetter;
                msg.OutputPayload = null;
                msg.ErrorMessage = $"Dead-lettered after {msg.RetryCount} retry attempt(s). Last error: {msg.ErrorMessage}";
                _log.LogWarning(
                    "MessageRetryWorker: message {MsgId} on channel {ChannelId} moved to DeadLetter after {Count} retries.",
                    msg.MessageId, msg.ChannelId, msg.RetryCount);
                try { await db.SaveChangesAsync(ct); } catch { /* non-fatal */ }
                continue;
            }

            // Calculate backoff delay for this attempt
            int baseDelay = Math.Max(1, channel.RetryDelaySeconds);
            int maxDelay  = Math.Max(baseDelay, channel.MaxRetryDelaySeconds > 0 ? channel.MaxRetryDelaySeconds : 300);
            int delaySeconds = channel.BackoffStrategy switch
            {
                BackoffStrategy.Exponential => (int)Math.Min(baseDelay * Math.Pow(2, msg.RetryCount), maxDelay),
                BackoffStrategy.Linear      => Math.Min(baseDelay * (msg.RetryCount + 1), maxDelay),
                _                           => baseDelay  // Fixed
            };

            // Check if enough time has passed since the message was last received/retried
            var nextRetryAt = (msg.DeliveredAt ?? msg.ReceivedAt).AddSeconds(delaySeconds);
            if (DateTime.UtcNow < nextRetryAt) continue;

            // The real output is kept (encrypted) while delivery fails. Without it there is nothing to
            // send, and an empty probe must never be reported as "Delivered".
            var secrets = scope.ServiceProvider.GetRequiredService<SecretProtector>();
            var storedOutput = secrets.Unprotect(msg.OutputPayload);
            if (string.IsNullOrEmpty(storedOutput))
            {
                msg.Status       = MessageStatus.DeadLetter;
                msg.ErrorMessage = $"Cannot retry: the transformed output was not stored for this message. Last error: {msg.ErrorMessage}";
                try { await db.SaveChangesAsync(ct); } catch { /* non-fatal */ }
                continue;
            }

            // Attempt re-delivery
            msg.RetryCount++;
            string? newError = null;

            try
            {
                var http = _httpFactory.CreateClient("CareConnectOutbound");
                using var retryReq = HttpDelivery.Build(channel, storedOutput, channel.OutputFormat.ToString(),
                                                        secrets.Unprotect(channel.DestHttpAuthToken));
                var response = await http.SendAsync(retryReq, ct);

                if (response.IsSuccessStatusCode)
                {
                    msg.Status      = MessageStatus.Delivered;
                    msg.DeliveredAt = DateTime.UtcNow;
                    msg.ErrorMessage = null;
                    msg.OutputPayload = null;   // delivered: drop the stored copy
                    _log.LogInformation(
                        "MessageRetryWorker: message {MsgId} on channel {ChannelId} delivered on retry {Count}.",
                        msg.MessageId, msg.ChannelId, msg.RetryCount);
                }
                else
                {
                    newError = $"Retry {msg.RetryCount}: Delivery failed — HTTP {(int)response.StatusCode}";
                    msg.ErrorMessage = newError;
                    _log.LogWarning(
                        "MessageRetryWorker: retry {Count} for {MsgId} failed with HTTP {Status}.",
                        msg.RetryCount, msg.MessageId, (int)response.StatusCode);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                newError = $"Retry {msg.RetryCount}: Delivery error — {ex.Message}";
                msg.ErrorMessage = newError;
                _log.LogWarning(
                    "MessageRetryWorker: retry {Count} for {MsgId} threw: {Err}",
                    msg.RetryCount, msg.MessageId, ex.Message);
            }

            // If this was the last retry and still failed → DeadLetter
            if (msg.Status == MessageStatus.Failed && msg.RetryCount >= maxRetries)
            {
                msg.Status       = MessageStatus.DeadLetter;
                msg.OutputPayload = null;   // minimise stored PHI once we stop retrying
                msg.ErrorMessage = $"Dead-lettered after {msg.RetryCount} retry attempt(s). Last error: {newError}";
                _log.LogWarning(
                    "MessageRetryWorker: message {MsgId} on channel {ChannelId} moved to DeadLetter.",
                    msg.MessageId, msg.ChannelId);
            }

            try { await db.SaveChangesAsync(ct); } catch { /* non-fatal */ }

            // Small gap between individual retries to avoid hammering a struggling target
            await Task.Delay(TimeSpan.FromMilliseconds(200), ct);
        }
    }
}
