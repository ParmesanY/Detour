namespace ServiceLib.Tests.Manager;

public class AntiCheatGuardTests
{
    [Test]
    public async Task Find_KnowsStrictAntiCheats()
    {
        await AntiCheatGuard.Find(["explorer", "FACEIT", "chrome"], null).Should().BeEqualTo("FACEIT");
        await AntiCheatGuard.Find(["VALORANT-Win64-Shipping.exe"], null).Should().BeEqualTo("Riot Vanguard (VALORANT)");
        await AntiCheatGuard.Find(["EasyAntiCheat_EOS"], null).Should().BeEqualTo("Easy Anti-Cheat");
        await AntiCheatGuard.Find(["mygame"], ["MyGame.exe"]).Should().BeEqualTo("mygame.exe");
    }

    [Test]
    public async Task Find_IgnoresAlwaysOnServicesAndOrdinaryGames()
    {
        // vgc (Vanguard's service) runs from boot: pausing on it would keep zapret off for good.
        await AntiCheatGuard.Find(["vgc", "explorer"], null).Should().BeNull();
        // Games without a driver-checking anti-cheat keep zapret.
        await AntiCheatGuard.Find(["SCPSL", "Terraria"], null).Should().BeNull();
    }

    [Test]
    public async Task Applies_OnlyWithZapretOnAndTheGuardSwitchedOn()
    {
        var on = new Config { ZapretItem = new() { Enabled = true }, AntiCheatPause = true };
        var zapretOff = new Config { ZapretItem = new() { Enabled = false } };
        var guardOff = new Config { ZapretItem = new() { Enabled = true } };

        await AntiCheatGuard.Applies(on).Should().BeEqualTo(OperatingSystem.IsWindows());
        await AntiCheatGuard.Applies(zapretOff).Should().BeFalse();
        await AntiCheatGuard.Applies(guardOff).Should().BeFalse();
    }

    [Test]
    public async Task Paused_AllZapretRulesGoThroughTheVpn()
    {
        var rules = new List<ConnectionRule>
        {
            new() { Target = "@youtube", Mode = EConnectionMode.ZapretThenVpn },
            new() { Target = "rutracker.org", Mode = EConnectionMode.Zapret },
            new() { Target = "@russia", Mode = EConnectionMode.Direct },
        };

        var c = ConnectionRuleCompiler.Compile(rules, null, zapretAvailable: false, zapretToVpn: true);

        await c.RoutingRules.Where(r => r.Domain?.Contains("domain:youtube.com") == true).All(r => r.OutboundTag == Global.ProxyTag).Should().BeTrue();
        await c.RoutingRules.Last(r => r.Domain?.Contains("domain:rutracker.org") == true).OutboundTag.Should().BeEqualTo(Global.ProxyTag);
        await c.ZapretDomains.Should().NotContain("rutracker.org");
        // Direct rules stay direct: the pause is about zapret only.
        await c.RoutingRules.Any(r => r.OutboundTag == Global.DirectTag && r.Domain?.Any(d => d.Contains("ozon.ru")) == true).Should().BeTrue();
    }
}
