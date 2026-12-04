namespace ServiceLib.Tests.Manager;

public class ByeDpiTests
{
    [Test]
    public async Task Args_ListenOnLoopbackWithTheAuthorsDefault()
    {
        var args = ByeDpiManager.BuildArgs(10950, null);

        await Assert.That(string.Join(' ', args)).IsEqualTo("--ip 127.0.0.1 --port 10950 " + ByeDpiManager.DefaultArgs);
    }

    [Test]
    public async Task Args_UserCantMoveItOffLoopback()
    {
        var args = ByeDpiManager.BuildArgs(10950, "--ip 0.0.0.0 -i0.0.0.0 -p 1080 -p1081 --split 2 --port=81 --fake -1");

        await Assert.That(string.Join(' ', args)).IsEqualTo("--ip 127.0.0.1 --port 10950 --split 2 --fake -1");
    }

    [Test]
    public async Task DirectRule_KeepsCiadpiOutOfItsOwnRoute()
    {
        var rule = ByeDpiManager.DirectRule();

        await Assert.That(rule.OutboundTag).IsEqualTo(Global.DirectTag);
        await Assert.That(rule.Process!).Contains(ByeDpiManager.ExeName);
    }

    [Test]
    public async Task PausedWithByeDpi_ZapretRulesUseItsOutbound()
    {
        var rules = new List<ConnectionRule>
        {
            new() { Target = "@youtube", Mode = EConnectionMode.ZapretThenVpn },
            new() { Target = "rutracker.org", Mode = EConnectionMode.Zapret },
        };

        // What ConnectionRulesManager passes while ByeDPI runs: zapret available, its SOCKS outbound, no VPN fallback.
        var c = ConnectionRuleCompiler.Compile(rules, null, zapretAvailable: true, Global.ZapretOutboundRemarks, zapretToVpn: false);

        await c.RoutingRules.Last(r => r.Domain?.Contains("domain:rutracker.org") == true).OutboundTag.Should().BeEqualTo(Global.ZapretOutboundRemarks);
        // YouTube goes to ByeDPI (QUIC to it stays blocked, as with zapret), never to the VPN.
        var youtube = c.RoutingRules.Where(r => r.Domain?.Contains("domain:youtube.com") == true).ToList();
        await youtube.Any(r => r.OutboundTag == Global.ZapretOutboundRemarks).Should().BeTrue();
        await youtube.Any(r => r.OutboundTag == Global.ProxyTag).Should().BeFalse();
    }
}
