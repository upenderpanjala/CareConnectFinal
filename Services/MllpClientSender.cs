using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;

namespace CareConnect.Services
{
    /// <summary>
    /// Sends one HL7 v2 message to a remote MLLP endpoint (host:port) and checks the ACK.
    /// Optional TLS with certificate validation ON by default.
    /// </summary>
    public static class MllpClientSender
    {
        private const byte StartBlock = 0x0B, EndBlock = 0x1C, CarriageReturn = 0x0D;
        private const int MaxAckBytes = 1024 * 1024;

        public sealed record SendResult(bool Ok, string AckCode, string Detail);

        public static async Task<SendResult> SendAsync(
            string address, string hl7Payload, bool useTls, bool skipCertCheck,
            int timeoutSeconds, CancellationToken ct = default)
        {
            // address: "host:port" or "mllp://host:port"
            var addr = address.Trim();
            if (addr.StartsWith("mllp://", StringComparison.OrdinalIgnoreCase)) addr = addr[7..];
            var idx = addr.LastIndexOf(':');
            if (idx <= 0 || !int.TryParse(addr[(idx + 1)..], out var port) || port < 1 || port > 65535)
                return new SendResult(false, "", "Destination must be host:port.");
            var host = addr[..idx].Trim().Trim('[', ']');

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, timeoutSeconds)));

            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(host, port, cts.Token);

                Stream stream = client.GetStream();
                if (useTls)
                {
                    var ssl = new SslStream(stream, leaveInnerStreamOpen: false, skipCertCheck
                        ? (_, _, _, _) => true            // test environments only
                        : null);
                    await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                    {
                        TargetHost = host,
                        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                        CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck
                    }, cts.Token);
                    stream = ssl;
                }

                // HL7 segments are separated by CR.
                var text  = hl7Payload.Replace("\r\n", "\r").Replace("\n", "\r").TrimEnd('\r') + "\r";
                var body  = Encoding.UTF8.GetBytes(text);
                var frame = new byte[body.Length + 3];
                frame[0] = StartBlock;
                Buffer.BlockCopy(body, 0, frame, 1, body.Length);
                frame[^2] = EndBlock;
                frame[^1] = CarriageReturn;
                await stream.WriteAsync(frame, cts.Token);
                await stream.FlushAsync(cts.Token);

                // Read the framed ACK
                var buf = new List<byte>(512);
                var one = new byte[1];
                bool started = false;
                int prev = 0;
                while (true)
                {
                    var n = await stream.ReadAsync(one, cts.Token);
                    if (n == 0) return new SendResult(false, "", "Connection closed before an ACK was received.");
                    int b = one[0];
                    if (!started) { started = b == StartBlock; continue; }
                    if (prev == EndBlock && b == CarriageReturn) { if (buf.Count > 0) buf.RemoveAt(buf.Count - 1); break; }
                    if (buf.Count > MaxAckBytes) return new SendResult(false, "", "ACK too large.");
                    buf.Add((byte)b);
                    prev = b;
                }

                var ack  = Encoding.UTF8.GetString(buf.ToArray());
                var msa  = ack.Split('\r', '\n').FirstOrDefault(l => l.StartsWith("MSA|", StringComparison.Ordinal));
                var code = msa?.Split('|').ElementAtOrDefault(1) ?? "";
                bool ok  = code is "AA" or "CA";
                var err  = msa?.Split('|').ElementAtOrDefault(3);
                return new SendResult(ok, code,
                    ok ? "ACK " + code
                       : $"Remote returned {(code == "" ? "no MSA segment" : code)}{(string.IsNullOrWhiteSpace(err) ? "" : ": " + err)}");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return new SendResult(false, "", $"Timed out after {Math.Max(5, timeoutSeconds)}s talking to {host}:{port}.");
            }
            catch (AuthenticationException ex)
            {
                return new SendResult(false, "", "TLS failed (certificate not trusted or name mismatch): " + ex.Message);
            }
            catch (Exception ex)
            {
                return new SendResult(false, "", $"{ex.GetType().Name}: {ex.Message}");
            }
        }
    }
}
