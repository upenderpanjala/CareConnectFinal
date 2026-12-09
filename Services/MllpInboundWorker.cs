using CareConnect.Data;
using CareConnect.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace CareConnect.Services
{
    // ─────────────────────────────────────────────────────────────────────────
    //  MllpInboundWorker
    //
    //  Listens on a TCP port for each Active channel whose SourceProtocol == MLLP.
    //  Implements the Minimal Lower Layer Protocol (MLLP) framing:
    //    • Start-block:  0x0B
    //    • End-block:    0x1C 0x0D
    //
    //  On receipt:
    //    • Strips MLLP framing
    //    • Routes message through RealTimeTransformationEngine.TransformAsync
    //    • Returns ACK or NACK wrapped in MLLP framing to the sender
    //
    //  One TcpListener per channel; listeners are recycled when channel
    //  configuration changes (detected on each 30-second poll interval).
    // ─────────────────────────────────────────────────────────────────────────

    public class MllpInboundWorker : BackgroundService
    {
        private const byte StartBlock = 0x0B;
        private const byte EndBlock   = 0x1C;
        private const byte CarriageReturn = 0x0D;
        private const int  MaxMessageBytes = 10 * 1024 * 1024; // 10 MB safety cap

        private readonly IServiceScopeFactory       _scopeFactory;
        private readonly ILogger<MllpInboundWorker> _log;

        // channelId → (TcpListener, port, CancellationTokenSource for that listener loop)
        private readonly Dictionary<int, (TcpListener Listener, int Port, CancellationTokenSource Cts)> _listeners = new();

        public MllpInboundWorker(
            IServiceScopeFactory       scopeFactory,
            ILogger<MllpInboundWorker> log)
        {
            _scopeFactory = scopeFactory;
            _log          = log;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _log.LogInformation("MllpInboundWorker started.");
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await ReconcileListenersAsync(stoppingToken);
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "MllpInboundWorker: error reconciling TCP listeners.");
                }
                await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
            }

            // Shutdown all listeners
            foreach (var (listener, _, cts) in _listeners.Values)
            {
                try { cts.Cancel(); listener.Stop(); } catch { /* ignore */ }
            }
            _log.LogInformation("MllpInboundWorker stopped.");
        }

        // ── Reconcile: start/stop TcpListeners to match active MLLP channels ──

        private async Task ReconcileListenersAsync(CancellationToken ct)
        {
            List<HL7Channel> activeMllpChannels;
            using (var scope = _scopeFactory.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                activeMllpChannels = await db.Channels
                    .Where(c => c.SourceProtocol == TransportProtocol.MLLP &&
                                c.Status == ChannelStatus.Active &&
                                c.SourcePort > 0)
                    .ToListAsync(ct);
            }

            var activeIds = activeMllpChannels.Select(c => c.Id).ToHashSet();

            // Stop listeners for channels no longer active / MLLP
            foreach (var id in _listeners.Keys.Where(k => !activeIds.Contains(k)).ToList())
            {
                var (listener, port, cts) = _listeners[id];
                try { cts.Cancel(); listener.Stop(); } catch { /* ignore */ }
                _listeners.Remove(id);
                _log.LogInformation("MllpInboundWorker: stopped MLLP listener on port {Port} for channel {Id}.", port, id);
            }

            // Start listeners for new channels or port changes
            foreach (var ch in activeMllpChannels)
            {
                if (_listeners.TryGetValue(ch.Id, out var existing))
                {
                    if (existing.Port == ch.SourcePort) continue; // unchanged
                    // Port changed — restart
                    try { existing.Cts.Cancel(); existing.Listener.Stop(); } catch { /* ignore */ }
                    _listeners.Remove(ch.Id);
                }

                try
                {
                    var tcpListener = new TcpListener(IPAddress.Any, ch.SourcePort);
                    tcpListener.Start();
                    var listenerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    _listeners[ch.Id] = (tcpListener, ch.SourcePort, listenerCts);

                    _log.LogInformation(
                        "MllpInboundWorker: MLLP listener started on port {Port} for channel {Id} ({Name}).",
                        ch.SourcePort, ch.Id, ch.Name);

                    // Accept connections in background
                    _ = AcceptConnectionsAsync(tcpListener, ch.Id, listenerCts.Token);
                }
                catch (Exception ex)
                {
                    _log.LogError(ex,
                        "MllpInboundWorker: failed to start TCP listener on port {Port} for channel {Id} ({Name}). " +
                        "Ensure the port is free and the process has permission to bind.",
                        ch.SourcePort, ch.Id, ch.Name);
                }
            }
        }

        // ── Accept loop — one per listener ───────────────────────────────────

        private async Task AcceptConnectionsAsync(TcpListener listener, int channelId, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var client = await listener.AcceptTcpClientAsync(ct);
                    // Handle each connection on its own task — do not await
                    _ = HandleClientAsync(client, channelId, ct);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    if (!ct.IsCancellationRequested)
                        _log.LogWarning(ex, "MllpInboundWorker: error accepting TCP client for channel {Id}.", channelId);
                }
            }
        }

        // ── Handle a single MLLP connection ──────────────────────────────────

        private async Task HandleClientAsync(TcpClient client, int channelId, CancellationToken ct)
        {
            var remote = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
            _log.LogDebug("MllpInboundWorker: connection from {Remote} on channel {Id}.", remote, channelId);

            using (client)
            using (var stream = client.GetStream())
            {
                stream.ReadTimeout  = 60_000; // 60 s read timeout
                stream.WriteTimeout = 30_000;

                try
                {
                    // A single TCP connection may carry multiple MLLP messages (pipelining)
                    while (!ct.IsCancellationRequested && client.Connected)
                    {
                        var rawMessage = await ReadMllpMessageAsync(stream, ct);
                        if (rawMessage == null) break; // connection closed cleanly

                        var hl7Text = Encoding.UTF8.GetString(rawMessage);
                        _log.LogDebug("MllpInboundWorker: received {Bytes} bytes from {Remote}.", rawMessage.Length, remote);

                        // Transform
                        string ackText;
                        try
                        {
                            ackText = await TransformAsync(channelId, hl7Text, ct);
                        }
                        catch (Exception ex)
                        {
                            _log.LogError(ex, "MllpInboundWorker: transform error for channel {Id}.", channelId);
                            ackText = BuildNack(hl7Text, "AE", ex.Message);
                        }

                        // Send MLLP-framed ACK/NACK back
                        var ackBytes = WrapMllp(ackText);
                        await stream.WriteAsync(ackBytes, ct);
                        await stream.FlushAsync(ct);
                    }
                }
                catch (OperationCanceledException) { /* shutdown */ }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "MllpInboundWorker: connection error from {Remote} on channel {Id}.", remote, channelId);
                }
            }
        }

        // ── MLLP framing: read one complete message ───────────────────────────

        private static async Task<byte[]?> ReadMllpMessageAsync(NetworkStream stream, CancellationToken ct)
        {
            // Wait for start-block byte (0x0B)
            // Async read so shutdown can cancel it and an idle (keep-alive) sender
            // is not dropped by the synchronous ReadTimeout.
            int b;
            var one = new byte[1];
            do
            {
                try
                {
                    var n = await stream.ReadAsync(one, ct);
                    if (n == 0) return null; // EOF
                    b = one[0];
                }
                catch (OperationCanceledException) { throw; }
                catch { return null; }
            }
            while (b != StartBlock);

            // Read until end-block sequence (0x1C 0x0D)
            var buf = new List<byte>(4096);
            var prev = 0;
            while (true)
            {
                if (buf.Count > MaxMessageBytes)
                    throw new InvalidDataException("MLLP message exceeds 10 MB safety limit.");

                int next;
                try
                {
                    var tmp = new byte[1];
                    var read = await stream.ReadAsync(tmp, ct);
                    if (read == 0) return null;
                    next = tmp[0];
                }
                catch (OperationCanceledException) { throw; }
                catch { return null; }

                if (prev == EndBlock && next == CarriageReturn)
                {
                    // Remove trailing EndBlock byte that was added to buf
                    if (buf.Count > 0) buf.RemoveAt(buf.Count - 1);
                    return buf.ToArray();
                }
                buf.Add((byte)next);
                prev = next;
            }
        }

        // ── Wrap ACK in MLLP framing ──────────────────────────────────────────

        private static byte[] WrapMllp(string message)
        {
            // HL7 uses \r as segment delimiter; convert \n → \r before sending
            var hl7 = message.Replace("\n", "\r");
            var body = Encoding.UTF8.GetBytes(hl7);
            var frame = new byte[1 + body.Length + 2];
            frame[0] = StartBlock;
            Buffer.BlockCopy(body, 0, frame, 1, body.Length);
            frame[^2] = EndBlock;
            frame[^1] = CarriageReturn;
            return frame;
        }

        // ── Route through RealTimeTransformationEngine ────────────────────────

        private async Task<string> TransformAsync(int channelId, string hl7Text, CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var db      = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var engine  = scope.ServiceProvider.GetRequiredService<RealTimeTransformationEngine>();

            var channel = await db.Channels
                .FirstOrDefaultAsync(c => c.Id == channelId, ct)
                ?? throw new InvalidOperationException($"Channel {channelId} not found.");

            // The engine loads the channel's mappings itself from the channel id.
            var result = await engine.TransformAsync(channel.Id, hl7Text, channel.OutputFormat.ToString());

            if (!string.IsNullOrWhiteSpace(result.Ack))
                return result.Ack;

            // Engine gave no ACK text: build one from the outcome so the sender
            // gets AA on success (no resend) and AE on failure.
            return result.Success
                ? BuildNack(hl7Text, "AA", string.Empty)
                : BuildNack(hl7Text, "AE", result.ErrorMessage ?? "Transformation failed.");
        }

        // ── Build a minimal NACK when transform fails ─────────────────────────

        private static string BuildNack(string hl7Text, string ackCode, string errorText)
        {
            // Parse MSH to echo back required fields
            var lines   = hl7Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var msh     = lines.FirstOrDefault(l => l.StartsWith("MSH", StringComparison.Ordinal)) ?? "MSH|^~\\&";
            var fields  = msh.Split('|');
            var fs      = fields.Length > 0 ? fields[0].Length > 3 ? msh[3].ToString() : "|" : "|";
            var sendApp = fields.Length > 2 ? fields[2] : "";
            var sendFac = fields.Length > 3 ? fields[3] : "";
            var recvApp = fields.Length > 4 ? fields[4] : "CareConnect";
            var recvFac = fields.Length > 5 ? fields[5] : "";
            var ctrl    = fields.Length > 9 ? fields[9] : "0";
            var msgType = fields.Length > 8 ? fields[8] : "ACK";
            var now     = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
            var safe    = errorText.Length > 200 ? errorText[..200] : errorText;

            var ack =
                $"MSH|^~\\&|{recvApp}|{recvFac}|{sendApp}|{sendFac}|{now}||ACK^A01|ACK{now}|P|2.5.1\r" +
                $"MSA|{ackCode}|{ctrl}\r";

            // A positive ACK (AA) carries no error segment.
            return ackCode == "AA"
                ? ack
                : ack + $"ERR|||207&Application Internal Error&HL70357||{safe}\r";
        }
    }
}
