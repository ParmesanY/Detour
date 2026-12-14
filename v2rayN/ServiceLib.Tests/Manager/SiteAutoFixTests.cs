namespace ServiceLib.Tests.Manager;

public class SiteAutoFixTests
{
    private static readonly DateTime T0 = new(2026, 11, 21, 12, 0, 0);
    /// <summary>Three other sites that work, so the network itself is fine.</summary>
    private static SiteAutoFixManager.Detector.Sample[] Healthy(string p) => [S(p + "h1", "ok1.com", 500, 9000), S(p + "h2", "ok2.com", 500, 9000), S(p + "h3", "ok3.com", 500, 9000)];

    private static SiteAutoFixManager.Detector.Sample S(string id, string? host, long up, long down, bool blocked = false) => new(id, host, up, down, blocked);

    [Test]
    public async Task FailuresKeepEveryProcessEvenAfterClose()
    {
        var detector = new SiteAutoFixManager.Detector();
        var browser = new MetadataItem { process = "Browser.exe" };
        var other = new MetadataItem { process = "Other.exe" };
        var config = new Config { ConnectionRules = [new() { Target = "browser.exe" }] };
        detector.Observe(T0, [.. Healthy("a"),
            S("1", "site.org", 500, 0) with { Metadata = browser },
            S("2", "site.org", 500, 0) with { Metadata = other },
            S("3", "site.org", 500, 0) with { Metadata = other }]);
        var host = detector.Observe(T0.AddSeconds(5), []).Single();
        var failures = detector.Failures(host);
        await Assert.That(SiteAutoFixPolicy.CanProbe(config, host, failures)).IsFalse();
        await Assert.That(SiteAutoFixPolicy.CanProbe(config, host, [other])).IsTrue();
        await Assert.That(SiteAutoFixPolicy.TryAppend(config, config.ConnectionRules, host, failures, EConnectionMode.Direct)).IsFalse();
    }

    [Test]
    public async Task CoveredAndUnknownTargetsSkipDirectProbe()
    {
        var meta = new MetadataItem { processPath = "/apps/Discord.exe", destinationIP = "192.0.2.7" };
        var host = SiteCheckManager.NormalizeHost("www.site.org", stripWww: false)!;
        await Assert.That(host).IsEqualTo("www.site.org");
        foreach (var target in new[] { "site.org", "full:www.site.org", "@discord", "/apps/Discord.exe",
                     "192.0.2.0/24", "192.0.2.7", "geosite:private", "geoip:private" })
        {
            var config = new Config { ConnectionRules = [new() { Target = target }] };
            await Assert.That(SiteAutoFixPolicy.CanProbe(config, host, [meta])).IsFalse();
        }
        var learned = new ConnectionRule { Target = "other.exe", LearnedDomains = ["site.org"] };
        var settings = new Config { ConnectionRules = [learned] };
        await Assert.That(SiteAutoFixPolicy.CanProbe(settings, host, [meta])).IsFalse();
        learned.LearnedDomains = [];
        learned.LearnedIps = ["192.0.2.7"];
        await Assert.That(SiteAutoFixPolicy.CanProbe(settings, host, [meta])).IsFalse();
        learned.LearnedIps = [];
        await Assert.That(SiteAutoFixPolicy.CanProbe(settings, host, [new()])).IsFalse();
        learned.Enabled = false;
        await Assert.That(SiteAutoFixPolicy.CanProbe(settings, host, [meta])).IsTrue();
    }

    [Test]
    public async Task FakeIpAndTemporaryOverridesCannotAuthorizeAutomaticChecks()
    {
        var config = new Config { ConnectionRules = [new() { Target = "192.0.2.0/24" }] };
        bool CanCheck(string ip) => SiteAutoFixPolicy.CanProbe(config, "site.org", [new() { destinationIP = ip }]);
        await Assert.That(CanCheck("198.18.0.4")).IsFalse();
        await Assert.That(CanCheck("::ffff:192.0.2.10")).IsFalse();
        await Assert.That(CanCheck("203.0.113.1")).IsTrue();
        config.ConnectionRulesOverride = EConnectionMode.Vpn;
        await Assert.That(CanCheck("203.0.113.1")).IsFalse();
        config.ConnectionRulesOverride = null;
        config.EmergencyItem = new() { Active = true };
        await Assert.That(CanCheck("203.0.113.1")).IsFalse();
    }

    [Test]
    public async Task ResolvedAddressesMustRespectManualAndLearnedIpRules()
    {
        var rule = new ConnectionRule { Target = "192.0.2.0/24", Mode = EConnectionMode.Block };
        var app = new ConnectionRule { Target = "other.exe", LearnedIps = ["203.0.113.42"] };
        var config = new Config { ConnectionRules = [rule, app] };
        MetadataItem[] failures = [new() { process = "browser.exe", destinationIP = "203.0.113.1" }];
        bool Allowed(params string[] values) =>
            SiteAutoFixPolicy.CanProbe(config, "site.org", failures, values.Select(value => IPAddress.Parse(value)).ToArray());
        await Assert.That(Allowed("203.0.113.1", "203.0.113.2")).IsTrue();
        await Assert.That(Allowed("203.0.113.1", "192.0.2.7")).IsFalse();
        await Assert.That(Allowed("203.0.113.42")).IsFalse();
    }

    [Test]
    public async Task UserEditsDuringProbeWinAndUnmatchedRuleGoesLast()
    {
        const string host = "new.example.org";
        MetadataItem[] failures = [new() { process = "browser.exe", destinationIP = "203.0.113.1" }];
        var config = new Config { ConnectionRules = ConnectionPresets.DefaultRules() };
        var snapshot = config.ConnectionRules;
        await Assert.That(SiteAutoFixPolicy.CanProbe(config, host, failures)).IsTrue();
        ConnectionRulesManager.ReplaceFromText(config, "other.org +vpn");
        bool Append() => SiteAutoFixPolicy.TryAppend(config, snapshot, host, failures, EConnectionMode.Direct);
        await Assert.That(Append()).IsFalse();
        snapshot = config.ConnectionRules;
        config.AutoFixSites = false;
        await Assert.That(Append()).IsFalse();
        config.AutoFixSites = true;
        snapshot.Add(new() { Target = "example.org", Mode = EConnectionMode.Block });
        await Assert.That(Append()).IsFalse();
        snapshot.RemoveAt(1);
        await Assert.That(Append()).IsTrue();
        await Assert.That(config.ConnectionRules.Select(r => r.Target).ToArray()).IsEquivalentTo(new[] { "other.org", host });
        await Assert.That(config.ConnectionRules.Last().Target).IsEqualTo(host);
    }

    [Test]
    public async Task ThreeFailedConnections_NoSuccess_Reported()
    {
        var d = new SiteAutoFixManager.Detector();
        d.Observe(T0, [.. Healthy("a"), S("1", "bank.ru", 500, 0), S("2", "bank.ru", 500, 300)]);
        d.Observe(T0.AddSeconds(5), [S("3", "bank.ru", 500, 0)]); // 1 and 2 closed with almost nothing back
        var result = d.Observe(T0.AddSeconds(10), []); // 3 closed too
        await Assert.That(result).IsEquivalentTo(new[] { "bank.ru" });
        // not again the same day
        d.Observe(T0.AddSeconds(15), [S("4", "bank.ru", 500, 0)]);
        await Assert.That(d.Observe(T0.AddSeconds(20), [])).IsEmpty();
    }

    [Test]
    public async Task EverythingFailing_IsTheNetwork_NotReported()
    {
        var d = new SiteAutoFixManager.Detector();
        d.Observe(T0, [S("1", "google.com", 500, 0), S("2", "google.com", 500, 0), S("3", "google.com", 500, 0), S("4", "x.com", 500, 0)]);
        await Assert.That(d.Observe(T0.AddSeconds(5), [])).IsEmpty();
    }

    [Test]
    public async Task OneSuccess_Clears()
    {
        var d = new SiteAutoFixManager.Detector();
        d.Observe(T0, [S("1", "site.com", 500, 0), S("2", "site.com", 500, 0), S("3", "site.com", 500, 0), S("4", "site.com", 500, 90_000)]);
        await Assert.That(d.Observe(T0.AddSeconds(5), [])).IsEmpty();
    }

    [Test]
    public async Task StuckOpenConnections_Count_IdleAndBlockedDont()
    {
        var d = new SiteAutoFixManager.Detector();
        d.Observe(T0, [.. Healthy("a"), S("1", "x.com", 600, 0), S("2", "x.com", 600, 0), S("3", "x.com", 600, 0), S("idle", "y.com", 0, 0), S("ad", "ads.net", 500, 0, blocked: true)]);
        var result = d.Observe(T0.AddSeconds(16), [S("1", "x.com", 600, 0), S("2", "x.com", 600, 0), S("3", "x.com", 600, 0), S("idle", "y.com", 0, 0), S("ad", "ads.net", 500, 0, blocked: true)]);
        await Assert.That(result).IsEquivalentTo(new[] { "x.com" });
    }

    [Test]
    public async Task ShortAnswers_AndNoHost_AreNotFailures()
    {
        var d = new SiteAutoFixManager.Detector();
        d.Observe(T0, [S("1", "cdn.com", 500, 2000), S("2", "cdn.com", 500, 2000), S("3", "cdn.com", 500, 2000), S("4", null, 500, 0)]);
        await Assert.That(d.Observe(T0.AddSeconds(5), [])).IsEmpty();
    }

    [Test]
    public async Task OldFailures_LeaveTheWindow()
    {
        var d = new SiteAutoFixManager.Detector();
        d.Observe(T0, [S("1", "a.ru", 500, 0), S("2", "a.ru", 500, 0)]);
        d.Observe(T0.AddSeconds(1), []);
        d.Observe(T0.AddMinutes(4), [S("3", "a.ru", 500, 0)]);
        await Assert.That(d.Observe(T0.AddMinutes(4).AddSeconds(1), [])).IsEmpty();
    }
}
