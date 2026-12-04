using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace ServiceLib.Tests.Handler;

public class NetCheckPacketFreezeTests
{
    [Test]
    public async Task ClassifyFreeze_DistinguishesPacketFreezeFromByteFreezeAndEarlyClose()
    {
        // Stalled after ~24 packets and only 5.5 KB received: packet-count freeze.
        var byPackets = new NetCheckReport.PacketProbeResult(true, true, 7, 24, 1_500, 5_500, Stalled: true, ServerClosed: false, "stalled");
        await Assert.That(NetCheckReport.ClassifyFreeze(byPackets)).IsEqualTo(NetCheckReport.FreezeKind.ByPackets);

        // Cleared 38 packets without stalling: pure 16 KB byte freeze.
        var passed = new NetCheckReport.PacketProbeResult(true, true, 15, 38, 2_500, 8_500, Stalled: false, ServerClosed: false, "");
        await Assert.That(NetCheckReport.ClassifyFreeze(passed)).IsEqualTo(NetCheckReport.FreezeKind.ByBytes);

        // Stalled only after receiving >= 13 KB wire bytes: looks like 16 KB volume freeze.
        var hitBytes = new NetCheckReport.PacketProbeResult(true, true, 12, 32, 2_000, 14_500, Stalled: true, ServerClosed: false, "stalled");
        await Assert.That(NetCheckReport.ClassifyFreeze(hitBytes)).IsEqualTo(NetCheckReport.FreezeKind.ByBytes);

        // Server closed keep-alive after only 2 rounds (~12 packets): inconclusive, never falsely called a freeze.
        var earlyClose = new NetCheckReport.PacketProbeResult(true, true, 2, 12, 800, 4_200, Stalled: false, ServerClosed: true, "");
        await Assert.That(NetCheckReport.ClassifyFreeze(earlyClose)).IsEqualTo(NetCheckReport.FreezeKind.Unknown);

        // No TLS handshake completed: inconclusive.
        var noTls = new NetCheckReport.PacketProbeResult(true, false, 0, 8, 500, 0, Stalled: true, ServerClosed: false, "silence");
        await Assert.That(NetCheckReport.ClassifyFreeze(noTls)).IsEqualTo(NetCheckReport.FreezeKind.Unknown);
    }

    [Test]
    public async Task ServerClosesConnection_ParsesHttp10AndConnectionHeaders()
    {
        await Assert.That(NetCheckReport.ServerClosesConnection("HTTP/1.1 200 OK\r\nContent-Length: 100")).IsFalse();
        await Assert.That(NetCheckReport.ServerClosesConnection("HTTP/1.1 200 OK\r\nConnection: keep-alive")).IsFalse();
        await Assert.That(NetCheckReport.ServerClosesConnection("HTTP/1.1 200 OK\r\nConnection: close")).IsTrue();
        await Assert.That(NetCheckReport.ServerClosesConnection("HTTP/1.1 200 OK\r\nConnection: Upgrade, Close")).IsTrue();
        await Assert.That(NetCheckReport.ServerClosesConnection("HTTP/1.0 200 OK\r\nServer: test")).IsTrue();
        await Assert.That(NetCheckReport.ServerClosesConnection("HTTP/1.0 200 OK\r\nConnection: keep-alive")).IsFalse();
    }

    [Test]
    public async Task BuildAdvice_PacketFreezeAdvisesXmuxAndUdpInsteadOfFragmentation()
    {
        var advice = NetCheckReport.BuildAdvice(
            dnsStubs: 0,
            byteFrozenHosting: [],
            packetFrozenHosting: [("Vultr", 25)],
            deadHosting: [],
            warpOpen: null,
            masqueOpen: false,
            sniDpi: false,
            blockedSites: [],
            ipBlocked: []);

        await Assert.That(advice.Count).IsEqualTo(1);
        await Assert.That(advice[0]).Contains("Vultr");
        await Assert.That(advice[0]).Contains("25");
        await Assert.That(advice[0]).Contains("xmux");
    }

    [Test]
    public async Task BuildAdvice_SeparatesPacketFreezeAndByteFreezeHostings()
    {
        var advice = NetCheckReport.BuildAdvice(
            dnsStubs: 0,
            byteFrozenHosting: ["Cloudflare"],
            packetFrozenHosting: [("Vultr", 24), ("Hetzner", 26)],
            deadHosting: [],
            warpOpen: null,
            masqueOpen: false,
            sniDpi: false,
            blockedSites: [],
            ipBlocked: []);

        await Assert.That(advice.Count).IsEqualTo(2);
        await Assert.That(advice[0]).Contains("Vultr, Hetzner");
        await Assert.That(advice[0]).Contains("25");
        await Assert.That(advice[1]).Contains("Cloudflare");
        await Assert.That(advice[1]).Contains("16");
    }

    [Test]
    public async Task ProbePackets_LoopbackKeepAlivePasses_ClassifiesAsByteFreeze()
    {
        using var cert = CreateSelfSignedCert();
        using var server = StartTlsHeadServer(cert, stallAfterRounds: null, closeAfterRounds: null);

        var result = await NetCheckReport.ProbePacketsAsync(
            IPAddress.Loopback, "localhost", "localhost", "/test", null, CancellationToken.None,
            server.Port, TimeSpan.FromSeconds(2));

        await Assert.That(result.Tcp).IsTrue();
        await Assert.That(result.Tls).IsTrue();
        await Assert.That(result.Stalled).IsFalse();
        await Assert.That(result.ServerClosed).IsFalse();
        await Assert.That(result.EstimatedPackets >= NetCheckReport.ClearPacketThreshold).IsTrue();
        await Assert.That(result.BytesReceived < NetCheckReport.ByteFreezeBoundary).IsTrue();
        await Assert.That(NetCheckReport.ClassifyFreeze(result)).IsEqualTo(NetCheckReport.FreezeKind.ByBytes);
        await Assert.That(NetCheckReport.FormatPackets(result)).Contains(result.EstimatedPackets.ToString());
    }

    [Test]
    public async Task ProbePackets_LoopbackStallsAfterFewSmallPackets_ClassifiesAsPacketFreeze()
    {
        using var cert = CreateSelfSignedCert();
        // Reply to 5 tiny HEAD requests, then hold the connection silent (simulating a ~20–25 packet TSPU freeze).
        using var server = StartTlsHeadServer(cert, stallAfterRounds: 5, closeAfterRounds: null);

        var result = await NetCheckReport.ProbePacketsAsync(
            IPAddress.Loopback, "localhost", "localhost", "/test", null, CancellationToken.None,
            server.Port, TimeSpan.FromMilliseconds(350));

        await Assert.That(result.Tcp).IsTrue();
        await Assert.That(result.Tls).IsTrue();
        await Assert.That(result.Stalled).IsTrue();
        await Assert.That(result.Rounds).IsEqualTo(5);
        await Assert.That(result.BytesReceived < NetCheckReport.ByteFreezeBoundary).IsTrue();
        await Assert.That(NetCheckReport.ClassifyFreeze(result)).IsEqualTo(NetCheckReport.FreezeKind.ByPackets);
    }

    [Test]
    public async Task ProbePackets_LoopbackServerClosesEarly_IsInconclusiveNotFreeze()
    {
        using var cert = CreateSelfSignedCert();
        using var server = StartTlsHeadServer(cert, stallAfterRounds: null, closeAfterRounds: 2);

        var result = await NetCheckReport.ProbePacketsAsync(
            IPAddress.Loopback, "localhost", "localhost", "/test", null, CancellationToken.None,
            server.Port, TimeSpan.FromSeconds(2));

        await Assert.That(result.Tcp).IsTrue();
        await Assert.That(result.Tls).IsTrue();
        await Assert.That(result.Stalled).IsFalse();
        await Assert.That(result.ServerClosed).IsTrue();
        await Assert.That(result.Rounds).IsEqualTo(2);
        await Assert.That(NetCheckReport.ClassifyFreeze(result)).IsEqualTo(NetCheckReport.FreezeKind.Unknown);
    }

    private static X509Certificate2 CreateSelfSignedCert()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var ephemeral = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        // Re-import via PKCS#12 so Windows SChannel can access the private key on SslStream.
        return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), null);
    }

    private sealed class LoopbackTlsServer(TcpListener listener, CancellationTokenSource cts, Task loop) : IDisposable
    {
        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

        public void Dispose()
        {
            cts.Cancel();
            listener.Stop();
            try { loop.Wait(TimeSpan.FromSeconds(1)); } catch { }
            cts.Dispose();
        }
    }

    private static LoopbackTlsServer StartTlsHeadServer(X509Certificate2 cert, int? stallAfterRounds, int? closeAfterRounds)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var cts = new CancellationTokenSource();
        var task = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync(cts.Token);
                client.NoDelay = true;
                await using var ssl = new SslStream(client.GetStream(), false);
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = cert,
                    ClientCertificateRequired = false,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                }, cts.Token);

                var buf = new byte[4096];
                var served = 0;
                while (!cts.IsCancellationRequested)
                {
                    var reqLen = await ReadUntilHeaderEndAsync(ssl, buf, cts.Token);
                    if (reqLen == 0)
                    {
                        break;
                    }
                    if (stallAfterRounds.HasValue && served >= stallAfterRounds.Value)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(30), cts.Token);
                        break;
                    }
                    served++;
                    var close = closeAfterRounds.HasValue && served >= closeAfterRounds.Value;
                    var resp = close
                        ? "HTTP/1.1 200 OK\r\nContent-Length: 65536\r\nConnection: close\r\n\r\n"
                        : "HTTP/1.1 200 OK\r\nContent-Length: 65536\r\nConnection: keep-alive\r\n\r\n";
                    await ssl.WriteAsync(Encoding.ASCII.GetBytes(resp), cts.Token);
                    await ssl.FlushAsync(cts.Token);
                    if (close)
                    {
                        break;
                    }
                }
            }
            catch
            {
                // expected on cancellation or client timeout
            }
        });
        return new(listener, cts, task);
    }

    private static async Task<int> ReadUntilHeaderEndAsync(Stream stream, byte[] buf, CancellationToken ct)
    {
        var filled = 0;
        while (filled < buf.Length)
        {
            var n = await stream.ReadAsync(buf.AsMemory(filled, buf.Length - filled), ct);
            if (n == 0)
            {
                return 0;
            }
            filled += n;
            for (var i = 0; i <= filled - 4; i++)
            {
                if (buf[i] == '\r' && buf[i + 1] == '\n' && buf[i + 2] == '\r' && buf[i + 3] == '\n')
                {
                    return filled;
                }
            }
        }
        return filled;
    }
}
