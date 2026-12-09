using CareConnect.Data;
using CareConnect.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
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
        private readonly IPAddress _bind;
        private readonly bool _enabled;
        private readonly SecretProtector _secrets;

        // channelId → (TcpListener, port, CancellationTokenSource for that listener loop)
        private sealed class ListenerState
        {
            public TcpListener Listener = null!;
            public int Port;
            public CancellationTokenSource Cts = null!;
            public string Signature = "";
            public X509Certificate2? Cert;
            public int Active;   // open connections (Interlocked)
        }

        private readonly Dictionary<int, ListenerState> _listeners = new();

        // Anything that needs a listener restart when it changes.
        private static string Sig(HL7Channel c) =>
            $"{c.SourceHost}|{c.SourcePort}|{c.MllpAllowedIps}|{c.MllpUseTls}|{c.MllpCertPath}|{c.MllpCertPassword}|{c.MllpMaxConnections}|{c.MllpIdleTimeoutSeconds}";

        // Listen on the IP the client entered on the channel (private or public NIC); otherwise the configured default.
        private IPAddress BindFor(HL7Channel c) =>
            IPAddress.TryParse(c.SourceHost?.Trim(), out var ip) ? ip : _bind;

        // "1.2.3.4" or "10.0.0.0/8" (IPv4 and IPv6). Empty list = allow everyone.
        private static bool IsAllowed(string? list, IPAddress? remote)
        {
            if (string.IsNullOrWhiteSpace(list)) return true;
            if (remote == null) return false;
            if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();

            foreach (var raw in list.Split(new[] { ',', ';', ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = raw.Split('/');
                if (!IPAddress.TryParse(parts[0], out var net)) continue;
                if (net.IsIPv4MappedToIPv6) net = net.MapToIPv4();
                if (net.AddressFamily != remote.AddressFamily) continue;

                var a = net.GetAddressBytes();
                var b = remote.GetAddressBytes();
                int bits = a.Length * 8;
                if (parts.Length == 2 && (!int.TryParse(parts[1], out bits) || bits < 0 || bits > a.Length * 8)) continue;

                bool match = true;
                for (int i = 0; i < a.Length && match; i++)
                {
                    int take = Math.Max(0, Math.Min(8, bits - i * 8));
                    if (take == 0) break;
                    int mask = (0xFF << (8 - take)) & 0xFF;
                    match = (a[i] & mask) == (b[i] & mask);
                }
                if (match) return true;
            }
            return false;
        }

        public MllpInboundWorker(
            IServiceScopeFactory       scopeFactory,
            ILogger<MllpInboundWorker> log,
            Microsoft.Extensions.Configuration.IConfiguration config,
            SecretProtector secrets)
        {
            _secrets = secrets;
            var addr = config["Mllp:BindAddress"];
            _bind = IPAddress.TryParse(addr, out var ip) ? ip : IPAddress.Any;
            _enabled = TransportSwitches.IsEnabled(config, "Mllp");
            _scopeFactory = scopeFactory;
            _log          = log;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_enabled) { _log.LogInformation("MllpInboundWorker disabled (Transports:Mllp:Enabled=false)."); return; }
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
            foreach (var st in _listeners.Values)
            {
                try { st.Cts.Cancel(); st.Listener.Stop(); st.Cert?.Dispose(); } catch { /* ignore */ }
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
                var st = _listeners[id];
                try { st.Cts.Cancel(); st.Listener.Stop(); st.Cert?.Dispose(); } catch { /* ignore */ }
                _listeners.Remove(id);
                _log.LogInformation("MllpInboundWorker: stopped MLLP listener on port {Port} for channel {Id}.", st.Port, id);
            }

            // Start listeners for new channels or port changes
            foreach (var ch in activeMllpChannels)
            {
                if (_listeners.TryGetValue(ch.Id, out var existing))
                {
                    if (existing.Signature == Sig(ch)) continue; // unchanged
                    // Port / security settings changed — restart
                    try { existing.Cts.Cancel(); existing.Listener.Stop(); existing.Cert?.Dispose(); } catch { /* ignore */ }
                    _listeners.Remove(ch.Id);
                }

                try
                {
                    // TLS required but certificate unusable -> do NOT fall back to plain text.
                    X509Certificate2? cert = null;
                    if (ch.MllpUseTls)
                    {
                        if (string.IsNullOrWhiteSpace(ch.MllpCertPath) || !File.Exists(ch.MllpCertPath))
                        {
                            _log.LogError("MllpInboundWorker: channel {Id} ({Name}) requires TLS but the certificate file was not found: {Path}. Listener NOT started.",
                                ch.Id, ch.Name, ch.MllpCertPath);
                            continue;
                        }
                        cert = new X509Certificate2(ch.MllpCertPath, _secrets.Unprotect(ch.MllpCertPassword));
                    }

                    var tcpListener = new TcpListener(BindFor(ch), ch.SourcePort);
                    tcpListener.Start();
                    var listenerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    var state = new ListenerState
                    {
                        Listener = tcpListener, Port = ch.SourcePort, Cts = listenerCts,
                        Signature = Sig(ch), Cert = cert
                    };
                    _listeners[ch.Id] = state;

                    _log.LogInformation(
                        "MllpInboundWorker: MLLP listener started on {Bind}:{Port} for channel {Id} ({Name}); TLS={Tls}, allow-list={Allow}, maxConn={Max}, idle={Idle}s.",
                        BindFor(ch), ch.SourcePort, ch.Id, ch.Name, ch.MllpUseTls,
                        string.IsNullOrWhiteSpace(ch.MllpAllowedIps) ? "off" : "on",
                        ch.MllpMaxConnections, ch.MllpIdleTimeoutSeconds);

                    // Accept connections in background
                    _ = AcceptConnectionsAsync(state, ch, listenerCts.Token);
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

        private async Task AcceptConnectionsAsync(ListenerState state, HL7Channel ch, CancellationToken ct)
        {
            var listener  = state.Listener;
            int channelId = ch.Id;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var client = await listener.AcceptTcpClientAsync(ct);

                    var remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
                    if (!IsAllowed(ch.MllpAllowedIps, remoteIp))
                    {
                        _log.LogWarning("MllpInboundWorker: REFUSED connection from {Ip} on channel {Id} (not in allowed list).", remoteIp, channelId);
                        client.Dispose();
                        continue;
                    }
                    if (ch.MllpMaxConnections > 0 && Volatile.Read(ref state.Active) >= ch.MllpMaxConnections)
                    {
                        _log.LogWarning("MllpInboundWorker: REFUSED connection from {Ip} on channel {Id} (max {Max} connections reached).", remoteIp, channelId, ch.MllpMaxConnections);
                        client.Dispose();
                        continue;
                    }

                    // Handle each connection on its own task — do not await
                    Interlocked.Increment(ref state.Active);
                    _ = HandleClientAsync(client, ch, state, ct);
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

        private async Task HandleClientAsync(TcpClient client, HL7Channel ch, ListenerState state, CancellationToken ct)
        {
            int channelId = ch.Id;
            var remote = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
            _log.LogDebug("MllpInboundWorker: connection from {Remote} on channel {Id}.", remote, channelId);

            try
            {
            using (client)
            using (var netStream = client.GetStream())
            {
                netStream.WriteTimeout = 30_000;
                Stream stream = netStream;

                try
                {
                    if (state.Cert != null)
                    {
                        var ssl = new SslStream(netStream, leaveInnerStreamOpen: false);
                        using var hs = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        hs.CancelAfter(TimeSpan.FromSeconds(15));
                        await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                        {
                            ServerCertificate = state.Cert,
                            ClientCertificateRequired = false,
                            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
                        }, hs.Token);
                        stream = ssl;
                    }

                    // A single TCP connection may carry multiple MLLP messages (pipelining)
                    while (!ct.IsCancellationRequested && client.Connected)
                    {
                        byte[]? rawMessage;
                        using (var rd = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            if (ch.MllpIdleTimeoutSeconds > 0)
                                rd.CancelAfter(TimeSpan.FromSeconds(ch.MllpIdleTimeoutSeconds));
                            try { rawMessage = await ReadMllpMessageAsync(stream, rd.Token); }
                            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                            {
                                _log.LogInformation("MllpInboundWorker: closed idle connection from {Remote} on channel {Id}.", remote, channelId);
                                break;
                            }
                        }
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
                            ackText = BuildNack(hl7Text, "AE", "Internal processing error");   // details stay in the server log, not sent to the remote sender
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
            finally
            {
                Interlocked.Decrement(ref state.Active);
            }
        }

        // ── MLLP framing: read one complete message ───────────────────────────

        private static async Task<byte[]?> ReadMllpMessageAsync(Stream stream, CancellationToken ct)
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
