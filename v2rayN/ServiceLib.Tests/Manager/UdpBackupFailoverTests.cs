namespace ServiceLib.Tests.Manager;

public class UdpBackupFailoverTests
{
    [Test]
    public async Task IsUdp_ClassifiesUdpAndTcpTransports()
    {
        await Assert.That(TransportStats.IsUdp("amneziawg")).IsTrue();
        await Assert.That(TransportStats.IsUdp("wireguard")).IsTrue();
        await Assert.That(TransportStats.IsUdp("hysteria2")).IsTrue();
        await Assert.That(TransportStats.IsUdp("tuic")).IsTrue();

        await Assert.That(TransportStats.IsUdp("vless-reality-xhttp")).IsFalse();
        await Assert.That(TransportStats.IsUdp("vless-reality")).IsFalse();
        await Assert.That(TransportStats.IsUdp("vless-ws")).IsFalse();
        await Assert.That(TransportStats.IsUdp("trojan")).IsFalse();
        await Assert.That(TransportStats.IsUdp("other")).IsFalse();
        await Assert.That(TransportStats.IsUdp(null)).IsFalse();
    }

    [Test]
    public async Task PickNext_PrefersUdpBackupWhenTcpFroze()
    {
        // Current TCP server on the same host froze: with preferUdp, UDP (Hysteria2 / AWG) goes ahead of XHTTP.
        var candidates = new List<FailoverManager.Candidate>
        {
            new("reality", 50, 0, Country: "DE", SameHost: true, TransportScore: TransportStats.Prior("vless-reality")),
            new("xhttp", 40, 1, Country: "DE", SameHost: true, TransportScore: TransportStats.Prior("vless-reality-xhttp")),
            new("hy2", 60, 2, Country: "DE", SameHost: true, TransportScore: TransportStats.Prior("hysteria2"), IsUdp: true),
        };

        await Assert.That(FailoverManager.PickNext(candidates, "reality", [], "DE", preferUdp: false)).IsEqualTo("xhttp");
        await Assert.That(FailoverManager.PickNext(candidates, "reality", [], "DE", preferUdp: true)).IsEqualTo("hy2");
    }

    [Test]
    public async Task PickNext_WhenTcpFroze_PrefersAmneziaWgOverHysteria2AndAnotherAsFirst()
    {
        var candidates = new List<FailoverManager.Candidate>
        {
            new("cur-tcp", 50, 0, Country: "DE", SameNetwork: true),
            new("tcp-other-as", 30, 1, Country: "DE", TransportScore: TransportStats.Prior("vless-xhttp")),
            new("udp-same-as", 40, 2, Country: "DE", SameNetwork: true, TransportScore: TransportStats.Prior("amneziawg"), IsUdp: true),
            new("udp-hy2-other-as", 60, 3, Country: "DE", SameNetwork: false, TransportScore: TransportStats.Prior("hysteria2"), IsUdp: true),
            new("udp-awg-other-as", 70, 4, Country: "DE", SameNetwork: false, TransportScore: TransportStats.Prior("amneziawg"), IsUdp: true),
        };

        // Among UDP backups in the same country, another AS beats same AS, and AWG prior (0.60) beats Hysteria2 (0.55).
        await Assert.That(FailoverManager.PickNext(candidates, "cur-tcp", [], "DE", preferUdp: true)).IsEqualTo("udp-awg-other-as");
        await Assert.That(FailoverManager.PickNext(candidates, "cur-tcp", ["udp-awg-other-as"], "DE", preferUdp: true)).IsEqualTo("udp-hy2-other-as");
        await Assert.That(FailoverManager.PickNext(candidates, "cur-tcp", ["udp-awg-other-as", "udp-hy2-other-as"], "DE", preferUdp: true)).IsEqualTo("udp-same-as");
    }

    [Test]
    public async Task PickNext_DoesNotPreferUdpWhenMapMarksUdpPoor()
    {
        // Detour Map reports Hysteria2 fails on this ISP (score 0.2 < PoorTransport): keep healthy TCP ahead.
        var candidates = new List<FailoverManager.Candidate>
        {
            new("cur-tcp", 50, 0, Country: "DE"),
            new("hy2-blocked", 30, 1, Country: "DE", TransportScore: 0.2, IsUdp: true),
            new("xhttp-ok", 70, 2, Country: "DE", TransportScore: 0.72, IsUdp: false),
        };

        await Assert.That(FailoverManager.PickNext(candidates, "cur-tcp", [], "DE", preferUdp: true)).IsEqualTo("xhttp-ok");
    }

    [Test]
    public async Task ShouldPreferUdp_RequiresFrozenTcpAndNoRecentUdpFailure()
    {
        var now = new DateTime(2026, 12, 4, 18, 0, 0);

        await Assert.That(FailoverManager.ShouldPreferUdp(frozenEpisode: true, currentIsUdp: false, now, DateTime.MinValue)).IsTrue();
        await Assert.That(FailoverManager.ShouldPreferUdp(frozenEpisode: false, currentIsUdp: false, now, DateTime.MinValue)).IsFalse();
        await Assert.That(FailoverManager.ShouldPreferUdp(frozenEpisode: true, currentIsUdp: true, now, DateTime.MinValue)).IsFalse();
        // A UDP server failed 3 minutes ago on this ISP: back off from UDP for the 10-minute window.
        await Assert.That(FailoverManager.ShouldPreferUdp(frozenEpisode: true, currentIsUdp: false, now, now.AddMinutes(-3))).IsFalse();
        // After the 10-minute window expires, UDP backup can be tried again.
        await Assert.That(FailoverManager.ShouldPreferUdp(frozenEpisode: true, currentIsUdp: false, now, now.AddMinutes(-11))).IsTrue();
    }

    [Test]
    public async Task VpnStrategy_SelectCandidates_SkipsPacketFragmentationOnFrozenHostingAs()
    {
        var xhttp = new ProfileItem { ConfigType = EConfigType.VLESS, Network = nameof(ETransport.xhttp), StreamSecurity = Global.StreamSecurity };
        var all = VpnStrategyManager.Strategies;

        var normal = VpnStrategyManager.SelectCandidates(all, xhttp, customJson: false, zapretRunning: false, frozenNetwork: false);
        var frozen = VpnStrategyManager.SelectCandidates(all, xhttp, customJson: false, zapretRunning: false, frozenNetwork: true);

        await Assert.That(normal.Any(s => !s.UsesWinws && !s.UsesTransport)).IsTrue();
        // On a frozen hosting AS, plain Xray packet/record splitting burns the packet budget and is skipped.
        await Assert.That(frozen.Any(s => !s.UsesWinws && !s.UsesTransport)).IsFalse();
        // Transport-level options (xmux, fingerprints) stay available.
        await Assert.That(frozen.Any(s => s.Transport == "xmux2")).IsTrue();
        await Assert.That(frozen.Any(s => s.Transport == "fp:firefox")).IsTrue();
    }
}
