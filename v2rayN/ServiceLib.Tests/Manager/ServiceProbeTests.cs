using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace ServiceLib.Tests.Manager;

public class ServiceProbeTests
{
    private const string Host = "sample.invalid";

    private static X509Certificate2 TestCertificate()
    {
        using var key = RSA.Create(2048);
        var req = new CertificateRequest($"CN={Host}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null);
    }

    // A real SOCKS handshake and TLS endpoint on loopback. Nothing is forwarded.
    private static async Task<ServiceProbeResult> Probe(string reply, bool beforeTls = false, bool stall = false,
        Action<int>? observe = null, string path = "/")
    {
        using var cert = TestCertificate();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = stop.Token;
        async Task Serve()
        {
            using var peer = await listener.AcceptTcpClientAsync(ct);
            var source = ((IPEndPoint)peer.Client.RemoteEndPoint!).Port;
            using var net = peer.GetStream();
            var greeting = new byte[2];
            await net.ReadExactlyAsync(greeting, ct);
            if (greeting[0] != 5) throw new InvalidDataException();
            await net.ReadExactlyAsync(new byte[greeting[1]], ct);
            await net.WriteAsync(new byte[] { 5, 0 }, ct);
            var req = new byte[5];
            await net.ReadExactlyAsync(req, ct);
            if (req[1] != 1 || req[3] != 3) throw new InvalidDataException();
            var address = new byte[req[4]];
            await net.ReadExactlyAsync(address, ct);
            await net.ReadExactlyAsync(new byte[2], ct);
            if (Encoding.ASCII.GetString(address) != Host) throw new InvalidDataException();
            ServiceProbe.ObserveAccess($"from 127.0.0.1:{source} accepted tcp:other.invalid:443 [in -> unrelated]");
            observe?.Invoke(source);
            if (beforeTls) return;
            ServiceProbe.ObserveAccess($"from 127.0.0.1:{source} accepted tcp:{Host}:443 [in -> secret-server-label]");
            await net.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 1, 187 }, ct);
            await using var ssl = new SslStream(net);
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = cert }, ct);
            using var reader = new StreamReader(ssl, leaveOpen: true);
            if (await reader.ReadLineAsync(ct) != $"GET {path} HTTP/1.1") throw new InvalidDataException();
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync(ct))) { }
            if (reply.Length > 0) await ssl.WriteAsync(Encoding.ASCII.GetBytes(reply), ct);
            if (stall) await Task.Delay(Timeout.Infinite, ct);
        }

        var server = Serve();
        var handler = new SocketsHttpHandler();
        handler.SslOptions.RemoteCertificateValidationCallback = (_, peer, _, _) => cert.Equals(peer);
        try
        {
            return await ServiceProbe.RunAsync(Host, port, TimeSpan.FromSeconds(stall ? 3 : 10), ct, handler, path);
        }
        finally
        {
            await stop.CancelAsync();
            try { await server; }
            catch (OperationCanceledException) when (stall) { }
        }
    }

    [Test]
    public async Task MediaChecksStaySeparateFromTheHomepageAndUseOnlyBuiltInPaths()
    {
        var probes = new List<string>();
        var sample = await ServiceProbe.DetailsAsync("youtube", (host, path) =>
        {
            probes.Add(host + path);
            return Task.FromResult(new ServiceProbeResult(host.Contains("googlevideo") ? ProbeStage.Tunnel : ProbeStage.Complete, TimeSpan.Zero));
        });
        await Assert.That(string.Join(" ", probes)).IsEqualTo("www.youtube.com/ i.ytimg.com/generate_204 redirector.googlevideo.com/generate_204");
        await Assert.That(sample.Health).IsEqualTo(ServiceHealth.Working);
        await Assert.That(sample.Parts.Single(p => p.Endpoint == ServiceEndpoint.Video).Reply.Health).IsEqualTo(ServiceHealth.Unavailable);
        await Assert.That(sample.Parts.Single(p => p.Endpoint == ServiceEndpoint.Thumbnails).Reply.Health).IsEqualTo(ServiceHealth.Working);
        var result = await Probe("HTTP/1.1 204 No Content\r\n\r\n", path: "/generate_204");
        await Assert.That(result.StatusCode).IsEqualTo(204);
        await Assert.That(result.BytesRead).IsEqualTo(0);
    }

    [Test]
    public async Task OnlyCurrentMatchingConnectionsCanIdentifyAnExit()
    {
        static ConnectionItem Sample(int port) => new()
        {
            start = DateTime.UtcNow, chains = ["proxy-auto", "proxy-example"],
            metadata = new() { sourceIP = Global.Loopback, sourcePort = port.ToString(), destinationPort = "443", host = Host },
        };
        var stale = await Probe("", beforeTls: true, observe: port =>
        {
            var sample = Sample(port);
            ServiceProbe.ObserveConnection(sample with { start = DateTime.UtcNow.AddMinutes(-1) });
            ServiceProbe.ObserveConnection(sample with { chains = ["proxy-auto", "server:one;two"] });
            ServiceProbe.ObserveConnection(sample with { metadata = sample.metadata! with { sourceIP = "192.0.2.1" } });
        });
        await Assert.That(stale.ExitNumber).IsNull();
        var exact = await Probe("", beforeTls: true, observe: port => ServiceProbe.ObserveConnection(Sample(port)));
        await Assert.That(exact.ExitNumber).IsNotNull();
        var xray = await Probe("", beforeTls: true, observe: port =>
            ServiceProbe.ObserveAccess($"127.0.0.1:{port} accepted tcp:{Host}:443 [in >> proxy-example]"));
        await Assert.That(xray.ExitNumber).IsEqualTo(exact.ExitNumber);
    }

    [Test]
    public async Task CanonicalHomepageMustBelongToThePreset()
    {
        var yt = ConnectionPresets.Services.Single(p => p.Id == "youtube");
        await Assert.That(SiteCheckManager.ServiceProbeHost(yt)).IsEqualTo("www.youtube.com");
        var other = yt with { ProbeUrls = ["https://www.youtube.com.other.invalid/"] };
        await Assert.That(SiteCheckManager.ServiceProbeHost(other)).IsEqualTo("youtube.com");
        await Assert.That(SiteCheckManager.ServiceProbeHost(yt with { ProbeUrls = ["http://www.youtube.com/"] })).IsEqualTo("youtube.com");
    }

    [Test]
    public async Task OnlyAFullSecondTransferAtTheSwitchThresholdCanConfirmTraffic()
    {
        var manager = new FailoverManager();
        var config = new Config { IndexId = "active", AutoFailover = true };
        var context = manager.Capture(config);
        var calls = 0;
        long bytes = 65536;
        Task<(TransportStats.Outcome?, long)> Transfer(CancellationToken token)
        {
            calls++;
            return Task.FromResult((FailoverManager.BulkOutcome(bytes, 65536), bytes));
        }
        for (var n = 1; n <= 2; n++)
            await Assert.That(await manager.ConfirmTransferAsync(config, context, n, Transfer, default)).IsFalse();
        await Assert.That(calls).IsEqualTo(0);
        await Assert.That(await manager.ConfirmTransferAsync(config, context, 3, Transfer, default)).IsTrue();
        await Assert.That(calls).IsEqualTo(1);
        bytes = 32000;
        await Assert.That(await manager.ConfirmTransferAsync(config, context, 3, Transfer, default)).IsFalse();
        bytes = 0;
        await Assert.That(await manager.ConfirmTransferAsync(config, context, 3, Transfer, default)).IsFalse();
        await Assert.That(calls).IsEqualTo(3);
    }

    [Test]
    public async Task SecondaryCheckRespectsRoutingAndManualChanges()
    {
        var manager = new FailoverManager();
        var config = new Config { IndexId = "active" };
        var context = manager.Capture(config);
        Task<bool> Skip() => manager.ConfirmTransferAsync(config, context, 3, _ => throw new InvalidOperationException(), default);
        await Assert.That(await Skip()).IsFalse();
        config.AutoFailover = true;
        config.ConnectionRules = [new() { Target = "cloudflare.com", Mode = EConnectionMode.Direct }];
        await Assert.That(await Skip()).IsFalse();
        config.ConnectionRules = [new() { Target = "speed.cloudflare.com", Mode = EConnectionMode.Vpn, Server = "other" }];
        await Assert.That(await Skip()).IsFalse();
        config.ConnectionRules = [];
        var pending = new TaskCompletionSource<(TransportStats.Outcome?, long)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var check = manager.ConfirmTransferAsync(config, context, 3, _ => pending.Task, default);
        config.IndexId = "manual";
        pending.SetResult((TransportStats.Outcome.Ok, 65536));
        await Assert.That(await check).IsFalse();
        await Assert.That(config.IndexId).IsEqualTo("manual");
    }

    [Test]
    public async Task TlsAndStatusAreSeparateFromBodyProgress()
    {
        var result = await Probe("HTTP/1.1 200 OK\r\nContent-Length: 65536\r\n\r\n" + new string('a', 24576));
        await Assert.That(result.Health).IsEqualTo(ServiceHealth.Working);
        await Assert.That(result.StatusCode).IsEqualTo(200);
        await Assert.That(result.BytesRead).IsEqualTo(24576);
        await Assert.That(result.ProxyReady <= result.TlsReady && result.TlsReady <= result.HeadersReady
            && result.HeadersReady <= result.Total).IsTrue();
        await Assert.That(result.ExitNumber).IsNotNull();
        await Assert.That(AppText.ServiceProbeDetails(result).Contains("secret-server-label")).IsFalse();
        var error = await Probe("HTTP/1.1 503 Unavailable\r\nContent-Length: 0\r\n\r\n");
        await Assert.That(error.Stage).IsEqualTo(ProbeStage.HttpError);
        await Assert.That(error.StatusCode).IsEqualTo(503);
        await Assert.That(error.ExitNumber).IsEqualTo(result.ExitNumber);
    }

    [Test]
    public async Task RedirectIsReportedWithoutFollowingIt()
    {
        var redirect = await Probe("HTTP/1.1 302 Found\r\nLocation: https://other.invalid/\r\nContent-Length: 0\r\n\r\n");
        await Assert.That(redirect.StatusCode).IsEqualTo(302);
        await Assert.That(redirect.Health).IsEqualTo(ServiceHealth.Working);
    }

    [Test]
    public async Task ClosedLocalPortAndUpstreamDisconnectAreDistinct()
    {
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)reserved.LocalEndPoint!).Port;
        var offline = await ServiceProbe.RunAsync(Host, port, TimeSpan.FromSeconds(3), default);
        await Assert.That(offline.Health).IsEqualTo(ServiceHealth.CoreOffline);
        await Assert.That(offline.ProxyReady).IsNull();
        var broken = await Probe("", beforeTls: true);
        await Assert.That(broken.Stage).IsEqualTo(ProbeStage.Tunnel);
        await Assert.That(broken.TlsReady).IsNull();
        await Assert.That(broken.ExitNumber).IsNull();
    }

    [Test]
    public async Task HeadersTimeoutIsNotAProxyFailure()
    {
        var stalled = await Probe("", stall: true);
        await Assert.That(stalled.Stage).IsEqualTo(ProbeStage.Headers);
        await Assert.That(stalled.TimedOut).IsTrue();
        await Assert.That(stalled.TlsReady).IsNotNull();
    }

    [Test]
    public async Task OneBrokenTunnelThenAllThenRecoveryDoNotChangeTheProfile()
    {
        var journal = new ServiceJournal();
        var config = new Config { IndexId = "chosen", AutoFailover = false };
        const string ok = "HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nok";
        await journal.CheckPinnedAsync(config, (p, _) => Probe(ok, beforeTls: p.Id == "discord"), default);
        await Assert.That(journal.BatchHealth(config, DateTime.Now)).IsEqualTo(ServiceBatchHealth.Partial);
        await Assert.That(journal.Read("discord", DateTime.Now).Probe?.Stage).IsEqualTo(ProbeStage.Tunnel);
        await journal.CheckPinnedAsync(config, (_, _) => Probe("", beforeTls: true), default);
        await Assert.That(journal.BatchHealth(config, DateTime.Now)).IsEqualTo(ServiceBatchHealth.NoResponse);
        await journal.CheckPinnedAsync(config, (_, _) => Probe(ok), default);
        await Assert.That(journal.BatchHealth(config, DateTime.Now)).IsEqualTo(ServiceBatchHealth.Working);
        await Assert.That(config.IndexId).IsEqualTo("chosen");
        await Assert.That(journal.Decisions().Count).IsEqualTo(0);
    }

    [Test]
    public async Task TruncatedBodyIsNotATimeout()
    {
        var partial = await Probe("HTTP/1.1 200 OK\r\nContent-Length: 8192\r\n\r\nabc");
        await Assert.That(partial.Stage).IsEqualTo(ProbeStage.Body);
        await Assert.That(partial.BytesRead).IsEqualTo(3);
        await Assert.That(partial.TimedOut).IsFalse();
    }

    [Test]
    public async Task PartialBodyAfterHttp200IsNotASuccess()
    {
        var result = await Probe("HTTP/1.1 200 OK\r\nContent-Length: 8192\r\n\r\nabc", stall: true);
        await Assert.That(result.TimedOut).IsTrue();
        await Assert.That(result.Stage).IsEqualTo(ProbeStage.Body);
        await Assert.That(result.StatusCode).IsEqualTo(200);
        await Assert.That(result.BytesRead).IsEqualTo(3);
        await Assert.That(result.Health).IsEqualTo(ServiceHealth.Unavailable);
    }
}
