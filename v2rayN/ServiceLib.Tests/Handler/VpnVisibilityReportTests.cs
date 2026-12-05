namespace ServiceLib.Tests.Handler;

public class VpnVisibilityReportTests
{
    [Test]
    [Arguments("xray", true)]
    [Arguments("sing-box.exe", true)]
    [Arguments("TOR", true)]
    [Arguments("winws", true)]
    [Arguments("winws2", true)]
    [Arguments("chrome", false)]
    [Arguments("svchost", false)]
    public async Task IsVpnProcess_MatchesKnownNames(string name, bool expected)
    {
        await Assert.That(VpnVisibilityReport.IsVpnProcess(name)).IsEqualTo(expected);
    }

    [Test]
    [Arguments("singbox_tun", "sing-tun Tunnel", true)]
    [Arguments("Detour", "WireGuard Tunnel", true)]
    [Arguments("AmneziaVPN", "AmneziaWG Tunnel", true)]
    [Arguments("Ethernet", "Intel(R) Ethernet Connection (14) I219-V", false)]
    [Arguments("Wi-Fi", "Intel(R) Wi-Fi 6 AX201 160MHz", false)]
    [Arguments("Teredo Tunneling Pseudo-Interface", "Teredo Tunneling Pseudo-Interface", false)]
    public async Task LooksLikeVpnAdapter_TellsTunnelsFromRealCards(string name, string description, bool expected)
    {
        await Assert.That(VpnVisibilityReport.LooksLikeVpnAdapter(name, description)).IsEqualTo(expected);
    }

    [Test]
    public async Task ParseSocksGreeting_ReadsTheChosenMethod()
    {
        await Assert.That(VpnVisibilityReport.ParseSocksGreeting([5, 0])).IsEqualTo(Socks5Auth.NoAuth);
        await Assert.That(VpnVisibilityReport.ParseSocksGreeting([5, 2])).IsEqualTo(Socks5Auth.Password);
        await Assert.That(VpnVisibilityReport.ParseSocksGreeting([5, 0xFF])).IsEqualTo(Socks5Auth.Password);
        // An HTTP API answering "HTTP/1.1 400" or a port that closed at once.
        await Assert.That(VpnVisibilityReport.ParseSocksGreeting("HT"u8)).IsEqualTo(Socks5Auth.NotSocks);
        await Assert.That(VpnVisibilityReport.ParseSocksGreeting([])).IsEqualTo(Socks5Auth.NotSocks);
    }

    [Test]
    public async Task ProxyFinding_OpenProxyIsAWarning()
    {
        await Assert.That(VpnVisibilityReport.ProxyFinding(10808, "xray.exe", Socks5Auth.NoAuth, false).Level).IsEqualTo(VisibilityLevel.Warn);
        await Assert.That(VpnVisibilityReport.ProxyFinding(10808, "xray.exe", Socks5Auth.Password, false).Level).IsEqualTo(VisibilityLevel.Ok);
        await Assert.That(VpnVisibilityReport.ProxyFinding(9090, "sing-box.exe", Socks5Auth.NotSocks, false).Level).IsEqualTo(VisibilityLevel.Info);
        var lan = VpnVisibilityReport.ProxyFinding(10808, "xray.exe", Socks5Auth.NoAuth, true);
        await Assert.That(lan.Text).IsNotEqualTo(VpnVisibilityReport.ProxyFinding(10808, "xray.exe", Socks5Auth.NoAuth, false).Text);
    }

    [Test]
    public async Task RussianServices_DirectOrZapretIsFine_VpnOrNoRuleIsNot()
    {
        await Assert.That(VpnVisibilityReport.RussianServicesFinding("gosuslugi.ru", EConnectionMode.Direct).Level).IsEqualTo(VisibilityLevel.Ok);
        await Assert.That(VpnVisibilityReport.RussianServicesFinding("gosuslugi.ru", EConnectionMode.Zapret).Level).IsEqualTo(VisibilityLevel.Ok);
        await Assert.That(VpnVisibilityReport.RussianServicesFinding("gosuslugi.ru", EConnectionMode.Vpn).Level).IsEqualTo(VisibilityLevel.Warn);
        await Assert.That(VpnVisibilityReport.RussianServicesFinding("gosuslugi.ru", null).Level).IsEqualTo(VisibilityLevel.Warn);
    }

    [Test]
    public async Task DefaultRules_SendRussianServicesDirect()
    {
        // The default rule set has "@russia direct": the check must find it for the hosts it looks at.
        var rules = new List<ConnectionRule> { new() { Target = "@russia", Mode = EConnectionMode.Direct, Enabled = true } };
        foreach (var host in new[] { "gosuslugi.ru", "online.sberbank.ru", "ozon.ru" })
        {
            await Assert.That(SiteCheckManager.FindRule(rules, host)?.Mode).IsEqualTo(EConnectionMode.Direct);
        }
    }

    [Test]
    public async Task TimeZone_RussianZoneWithForeignExitIsNoted()
    {
        var mismatch = VpnVisibilityReport.TimeZoneFinding("Russian Standard Time", "Moscow", "NL", "Netherlands");
        await Assert.That(mismatch!.Level).IsEqualTo(VisibilityLevel.Info);
        await Assert.That(mismatch.Text).Contains("Netherlands");

        await Assert.That(VpnVisibilityReport.TimeZoneFinding("Europe/Moscow", "Moscow", "RU", "Russia")!.Level).IsEqualTo(VisibilityLevel.Ok);
        await Assert.That(VpnVisibilityReport.TimeZoneFinding("W. Europe Standard Time", "Berlin", "NL", "Netherlands")!.Level).IsEqualTo(VisibilityLevel.Ok);
        await Assert.That(VpnVisibilityReport.TimeZoneFinding("Russian Standard Time", "Moscow", null, null)).IsNull();
    }

    [Test]
    public async Task Format_MarksLevelsAndCountsWarnings()
    {
        var text = VpnVisibilityReport.Format(
        [
            new(VisibilityLevel.Ok, "fine"),
            new(VisibilityLevel.Info, "seen", "can't hide"),
            new(VisibilityLevel.Warn, "open proxy", "lock it"),
        ], new DateTime(2026, 12, 3, 23, 0, 0));

        await Assert.That(text).Contains("[ok] fine");
        await Assert.That(text).Contains("[i]  seen");
        await Assert.That(text).Contains("[!]  open proxy");
        await Assert.That(text).Contains("→ lock it");
        await Assert.That(text).Contains(string.Format(AppText.VisSummaryWarn, 1));
    }
}
