namespace ServiceLib.Tests.Manager;

public class TransportPriorTests
{
    [Test]
    public async Task Priors_NeverPushATransportToTheEnd()
    {
        foreach (var kind in new[] { "vless-reality-xhttp", "vless-xhttp", "vless-ws", "vless-grpc", "vless-reality", "amneziawg",
                     "vless-tls", "trojan", "hysteria2", "tuic", "wireguard", "shadowsocks", "other" })
        {
            await (TransportStats.Prior(kind) >= FailoverManager.PoorTransport).Should().BeTrue().Because(kind);
        }
    }

    [Test]
    public async Task SameMachine_XhttpBeforeHysteria2WhenRealityFroze()
    {
        // One server with three transports; REALITY (current) froze. Without map data the public prior decides.
        var candidates = new List<FailoverManager.Candidate>
        {
            new("reality", 50, 0, SameHost: true, TransportScore: TransportStats.Prior("vless-reality")),
            new("hy2", 40, 1, SameHost: true, TransportScore: TransportStats.Prior("hysteria2")),
            new("xhttp", 60, 2, SameHost: true, TransportScore: TransportStats.Prior("vless-xhttp")),
        };

        await FailoverManager.PickNext(candidates, "reality", []).Should().BeEqualTo("xhttp");
    }

    [Test]
    public async Task MapData_StillWinsOverThePrior()
    {
        var candidates = new List<FailoverManager.Candidate>
        {
            new("current", 50, 0, SameHost: true),
            // On this ISP the map says Hysteria2 passes 90 %, XHTTP only 55 %.
            new("hy2", 40, 1, SameHost: true, TransportScore: 0.9),
            new("xhttp", 60, 2, SameHost: true, TransportScore: 0.55),
        };

        await FailoverManager.PickNext(candidates, "current", []).Should().BeEqualTo("hy2");
    }
}
