namespace ServiceLib.Tests.Manager;

public class RulePreviewTests
{
    private static Config Rules(string text)
    {
        var config = new Config();
        if (ConnectionRulesManager.ReplaceFromText(config, text).Count > 0) throw new InvalidDataException();
        return config;
    }

    private static RulePreview.Result Predict(Config config, string input, string app = "", bool udp = false, bool sing = false) =>
        RulePreview.Evaluate(config, RulePreview.Query.Parse(input, app, udp)!, sing: sing);

    [Test]
    public async Task OrderExplainsDisabledAndShadowedRulesWithoutMutatingSavedRules()
    {
        var before = Rules("# video.a.test +block\na.test +direct\nfull:video.a.test +vpn");
        var saved = RuleEdit.Snapshot.Read(before);
        var draft = before.RuleDraft();
        draft.ConnectionRules.Reverse();
        var old = Predict(before, "https://VIDEO.a.test/anything");
        var next = Predict(draft, "video.a.test");
        await Assert.That(old.Number).IsEqualTo(2);
        await Assert.That(old.Disabled.Single()).IsEqualTo(1);
        await Assert.That(old.Shadowed.Single()).IsEqualTo(3);
        await Assert.That(old.Direct).IsTrue();
        await Assert.That(next.Outbound).IsEqualTo(Global.ProxyTag);
        await Assert.That(Predict(draft, "child.video.a.test").Direct).IsTrue();
        await Assert.That(Predict(draft, "nota.test").Outbound).IsEqualTo("default");
        await Assert.That(RuleEdit.Snapshot.Read(before) == saved).IsTrue();
    }

    [Test]
    public async Task UnknownHigherPriorityRuleNeverPromisesALowerMatch()
    {
        foreach (var target in new[] { "geosite:unknown", @"regexp:^a\.test$" })
        {
            var forecast = Predict(Rules($"{target} +block\na.test +vpn"), "a.test");
            await Assert.That(forecast.Outbound).IsNull();
            await Assert.That(forecast.Number).IsEqualTo(1);
            await Assert.That(forecast.Shadowed.Single()).IsEqualTo(2);
        }
        var resolve = Rules("192.0.2.0/24 +block\na.test +direct");
        resolve.RoutingBasicItem = new() { DomainStrategy = Global.IPOnDemand };
        await Assert.That(Predict(resolve, "a.test").Outbound).IsNull();
        resolve.RoutingBasicItem.DomainStrategy = Global.AsIs;
        await Assert.That(Predict(resolve, "a.test").Direct).IsTrue();
        await Assert.That(Predict(Rules("geoip:private +block\n1.2.3.4 +vpn"), "1.2.3.4").Outbound).IsNull();
    }

    [Test]
    public async Task TunRejectsPrecedeRulesOnBothCores()
    {
        var config = Rules("a.test +direct\n224.0.0.251 +vpn\nff02::fb +direct");
        await Assert.That(Predict(config, "a.test:5353", udp: true).Direct).IsTrue();
        config.TunModeItem = new() { EnableTun = true, EnableLegacyProtect = false };
        foreach (var sing in new[] { false, true })
        {
            foreach (var port in new[] { 135, 137, 138, 139, 5353 })
            {
                var match = Predict(config, $"a.test:{port}", udp: true, sing: sing);
                await Assert.That(match.Block).IsTrue();
                await Assert.That(match.Number).IsEqualTo(0);
                await Assert.That(match.Shadowed.Single()).IsEqualTo(1);
                await Assert.That(Predict(config, $"a.test:{port}", sing: sing).Direct).IsTrue();
            }
            await Assert.That(Predict(config, "a.test:136", udp: true, sing: sing).Direct).IsTrue();
            await Assert.That(Predict(config, "a.test:140", udp: true, sing: sing).Direct).IsTrue();
            await Assert.That(Predict(config, "224.0.0.251:53", sing: sing).Block).IsTrue();
            await Assert.That(Predict(config, "ff02::fb", sing: sing).Block).IsTrue();
        }
        config.RoutingBasicItem = new() { DomainStrategy = Global.IPOnDemand };
        var unknown = Predict(config, "a.test");
        await Assert.That(unknown.Outbound).IsNull();
        await Assert.That(unknown.Tun).IsTrue();
        await Assert.That(Predict(config, "a.test", sing: true).Direct).IsTrue();
        await Assert.That(Predict(config, "a.test:5353", udp: true).Block).IsTrue();
    }

    [Test]
    public async Task DnsInterceptionDependsOnTheInboundCore()
    {
        var config = Rules("192.0.2.1 +direct");
        config.TunModeItem = new() { EnableLegacyProtect = false };
        var dns = "192.0.2.1:53";
        await Assert.That(Predict(config, dns).Direct).IsTrue();
        var result = Predict(config, dns, udp: true, sing: true);
        await Assert.That(result.Outbound).IsEqualTo(Global.DnsOutboundTag);
        var lines = new StringBuilder();
        RulePreview.Describe(lines, "Test", result, null, [], true);
        await Assert.That(lines.ToString().Contains(AppText.PreviewDns)).IsTrue();
        config.TunModeItem.DnsMode = "Disabled";
        await Assert.That(Predict(config, dns, sing: true).Direct).IsTrue();
        config.TunModeItem.EnableTun = true;
        await Assert.That(Predict(config, dns).Outbound).IsEqualTo(Global.DnsOutboundTag);
        config.TunModeItem.EnableLegacyProtect = true;
        await Assert.That(Predict(config, dns).Direct).IsTrue();
    }

    [Test]
    public async Task SingboxDropsOnlyOwnTunAddressesAndKeepsTheResolver()
    {
        var config = Rules("192.0.2.0/24 +direct\n2001:db8::/32 +direct");
        config.TunModeItem = new() { EnableTun = true, IPv4Address = "192.0.2.1/30", IPv6Address = "2001:db8::1/126" };
        await Assert.That(Predict(config, "192.0.2.1", sing: true).Block).IsTrue();
        await Assert.That(Predict(config, "192.0.2.2", sing: true).Direct).IsTrue();
        await Assert.That(Predict(config, "2001:db8::1", sing: true).Direct).IsTrue();
        config.TunModeItem.EnableIPv6Address = true;
        await Assert.That(Predict(config, "2001:db8::1", sing: true).Block).IsTrue();
        await Assert.That(Predict(config, "2001:db8::2", sing: true).Direct).IsTrue();
        config.TunModeItem.EnableLegacyProtect = false;
        await Assert.That(Predict(config, "192.0.2.1").Direct).IsTrue();
    }

    [Test]
    public async Task ResolveAfterMissDefersIpRulesAndHonorsCoreStrategy()
    {
        var config = Rules("192.0.2.0/24 +block\na.test +direct");
        config.RoutingBasicItem = new() { DomainStrategy = Global.IPIfNonMatch };
        var domain = RulePreview.Query.Parse("a.test")!;
        await Assert.That(Predict(config, "a.test").Direct).IsTrue();
        var missed = Predict(config, "b.test");
        await Assert.That(missed.Outbound).IsNull();
        await Assert.That(missed.Number).IsEqualTo(1);
        await Assert.That(Predict(config, "198.51.100.1").Outbound).IsEqualTo("default");
        await Assert.That(RulePreview.Evaluate(config, domain, routingStrategy: Global.IPOnDemand).Outbound).IsNull();
        await Assert.That(RulePreview.Evaluate(config, domain, sing: true, routingStrategy: Global.IPOnDemand).Direct).IsTrue();
        config.RoutingBasicItem.DomainStrategy = Global.IPOnDemand;
        await Assert.That(RulePreview.Evaluate(config, domain, routingStrategy: Global.AsIs).Direct).IsTrue();
        await Assert.That(Predict(config, "a.test", sing: true).Outbound).IsNull();
    }

    [Test]
    public async Task PresetsOverridesAndQuicUseRealCompiler()
    {
        var config = Rules("special.test +block\n@youtube +vpn\nexample.org +zapret");
        await Assert.That(Predict(config, "i.ytimg.com").Rule!.Target).IsEqualTo("@youtube");
        await Assert.That(Predict(config, "i.ytimg.com").Pattern).IsEqualTo("domain:ytimg.com");
        await Assert.That(Predict(config, "example.org", udp: true).Block).IsTrue();
        await Assert.That(Predict(config, "example.org:8443", udp: true).Direct).IsTrue();
        await Assert.That(Predict(config, "example.org").Direct).IsTrue();
        config.ConnectionRulesOverride = EConnectionMode.Direct;
        await Assert.That(Predict(config, "i.ytimg.com").Direct).IsTrue();
        await Assert.That(Predict(config, "special.test").Block).IsTrue();
        config.ConnectionRulesOverride = EConnectionMode.Vpn;
        await Assert.That(Predict(config, "example.org", udp: true).Outbound).IsEqualTo(Global.ProxyTag);
    }

    [Test]
    public async Task ProcessPathsLearnedTargetsAndSubnets()
    {
        var config = Rules("game.exe +vpn\n192.0.2.0/24 +direct\n2001:db8:1::/48 +block");
        config.ConnectionRules[0].LearnedDomains = ["learned.test"];
        await Assert.That(Predict(config, "game.exe").Number).IsEqualTo(1);
        await Assert.That(Predict(config, "192.0.2.5", @"C:\Games\GAME.exe").Number).IsEqualTo(1);
        await Assert.That(Predict(config, "learned.test").Number).IsEqualTo(1);
        await Assert.That(Predict(config, "192.0.2.5").Direct).IsTrue();
        await Assert.That(Predict(config, "2001:db8:1::7").Block).IsTrue();
        await Assert.That(Predict(config, "2001:db8:2::7").Outbound).IsEqualTo("default");
        await Assert.That(Predict(Rules(@"C:\Games\app.exe +vpn"), "app.exe").Outbound).IsNull();
        await Assert.That(RulePreview.Query.Parse("192.0.2.1/24")).IsNull();
        await Assert.That(RulePreview.Query.Parse("file:///C:/test")).IsNull();
        await Assert.That(RulePreview.Query.Parse("https://user:pass@a.test/")).IsNull();
    }

    [Test]
    public async Task PinnedNodePreviewNeverAdvertisesFallback()
    {
        var result = Predict(Rules("a.test +vpn = !Canada | ca.example.org"), "a.test");
        var main = new ProfileItem { IndexId = "main", Subid = "sub" };
        var text = new StringBuilder();
        RulePreview.Describe(text, "Pin", result, main, [new("ca", "Canada", "sub", -1)], false);
        await Assert.That(text.ToString().Contains("ca.example.org")).IsTrue();
        await Assert.That(text.ToString().Contains(AppText.PreviewPinned)).IsTrue();
        RulePreview.Describe(text.Clear(), "Missing", result, main, [], false);
        await Assert.That(text.ToString().Contains(AppText.PreviewPinBlocked)).IsTrue();
        await Assert.That(text.ToString().Contains(AppText.RuleServerMain)).IsFalse();
    }

    [Test]
    public async Task ServerNameAmbiguityNeverDependsOnProviderOrder()
    {
        var pool = new List<ServiceServerResolver.Candidate> {
            new("p1", "Node", "s", 14), new("p2", "NODE", "s", 12), new("p3", "Backup A", "s", 38) };
        foreach (var list in new[] { pool, pool.AsEnumerable().Reverse().ToList() })
        {
            await Assert.That(ServiceServerResolver.Lookup("node", "s", list).Count).IsEqualTo(2);
            await Assert.That(ServiceServerResolver.Pick("Node", "main", "s", list)).IsNull();
            await Assert.That(ServiceServerResolver.PickFirstAlive(["Node", "Backup"], "main", "s", list)).IsEqualTo("p3");
            var result = Predict(Rules("a.test +vpn = Node; Missing; Backup"), "a.test");
            var lines = new StringBuilder();
            RulePreview.Describe(lines, "Test", result, new ProfileItem { IndexId = "main", Subid = "s" }, list, false);
            await Assert.That(lines.ToString().Contains(AppText.PreviewAmbiguous)).IsTrue();
            await Assert.That(lines.ToString().Contains(AppText.PreviewMissing)).IsTrue();
            await Assert.That(lines.ToString().Contains(AppText.PreviewPartial)).IsTrue();
            await Assert.That(lines.ToString().Contains("→ Backup A")).IsTrue();
        }
    }

    [Test]
    public async Task DraftLineNumbersIncludeBlankLinesAndComments()
    {
        var config = new Config();
        var lines = new List<int>();
        await Assert.That(ConnectionRulesManager.ReplaceFromText(config,
            "\n# A comment, not a rule\n# a.test +block\n\na.test +direct\nfull:video.a.test +vpn", lines).Count).IsEqualTo(0);
        var result = RulePreview.Evaluate(config, RulePreview.Query.Parse("video.a.test")!, sourceLines: lines);
        await Assert.That(result.Number).IsEqualTo(5);
        await Assert.That(result.Disabled.Single()).IsEqualTo(3);
        await Assert.That(result.Shadowed.Single()).IsEqualTo(6);
    }

    [Test]
    public async Task SelectorShowsStartingServerAndFallsBackToMainForAnEmptyList()
    {
        var pool = new List<ServiceServerResolver.Candidate> {
            new("p1", "A", "s", -1), new("p2", "B", "s", 13) };
        var main = new ProfileItem { IndexId = "main", Subid = "s" };
        string Forecast(string serverList, bool sing)
        {
            var lines = new StringBuilder();
            RulePreview.Describe(lines, "Test", Predict(Rules($"a.test +vpn = {serverList}"), "a.test"), main, pool, sing);
            return lines.ToString();
        }
        var live = Forecast("A; B", true);
        await Assert.That(live.Contains("→ A")).IsTrue();
        await Assert.That(live.Contains(AppText.PreviewFailed)).IsTrue();
        await Assert.That(live.Contains(AppText.PreviewSelector)).IsTrue();
        await Assert.That(Forecast("A; B", false).Contains("→ B")).IsTrue();
        var empty = Forecast("C; D", true);
        await Assert.That(empty.Contains($"→ {AppText.RuleServerMain}")).IsTrue();
        await Assert.That(empty.Contains(AppText.PreviewSelector)).IsFalse();
    }

    [Test, NotInParallel]
    [Arguments("new-hold")]
    [Arguments("cancel")]
    [Arguments("profile-round-trip")]
    [Arguments("rule-change")]
    [Arguments("learning")]
    [Arguments("override")]
    public async Task DeferredRulesCannotReplaceAChangedConfigurationAtTheFinalWrite(string scenario)
    {
        var config = Rules("old.test +block");
        config.IndexId = "active";
        var edit = new RuleEdit(config, Rules("new.test +vpn"));
        var pause = new SwitchPause();
        var guard = pause.CaptureProfileGuard();
        var path = Utils.GetConfigPath(Global.ConfigFileName);
        var old = File.Exists(path) ? await File.ReadAllTextAsync(path) : null;
        bool reviewed = false;
        bool Recheck()
        {
            reviewed = config.ConnectionRules.Single().Target == "old.test";
            switch (scenario)
            {
                case "new-hold": pause.SetApps([new(1, AppRoute.Unknown)]); break;
                case "profile-round-trip": config.IndexId = "other"; config.IndexId = "active"; break;
                case "rule-change": ConnectionRulesManager.ReplaceFromText(config, "external.test +block"); break;
                case "learning": config.ConnectionRules[0].LearnedDomains = ["learned.test"]; break;
                case "override": config.ConnectionRulesOverride = EConnectionMode.Direct; break;
                case "cancel": return false;
            }
            return guard();
        }
        await Assert.That(await ConfigHandler.SaveConfig(config, edit, Recheck)).IsEqualTo(-1);
        await Assert.That(reviewed).IsTrue();
        var content = File.Exists(path) ? await File.ReadAllTextAsync(path) : null;
        await Assert.That(content == old).IsTrue();
        await Assert.That(config.ConnectionRules.Single().Target).IsEqualTo(scenario == "rule-change" ? "external.test" : "old.test");
        if (scenario == "learning") await Assert.That(config.ConnectionRules.Single().LearnedDomains!.Single()).IsEqualTo("learned.test");
    }

    [Test]
    public async Task UndoRequiresSameSavedRevisionAndFailedSavesDoNotPublish()
    {
        var config = Rules("a.test +block");
        var before = RuleEdit.Snapshot.Read(config);
        var draft = Rules("b.test +vpn");
        draft.ConnectionRulesOverride = EConnectionMode.Direct;
        var change = new RuleEdit(config, draft);
        Task<int> Ok(Config c) => Task.FromResult(0);
        await Assert.That(await change.ApplyAsync(config, save: _ => Task.FromResult(-1))).IsFalse();
        await Assert.That(RuleEdit.Snapshot.Read(config) == before).IsTrue();
        await Assert.That(await change.ApplyAsync(config, save: Ok)).IsTrue();
        await Assert.That(await change.ApplyAsync(config, true, Ok)).IsTrue();
        await Assert.That(RuleEdit.Snapshot.Read(config) == before).IsTrue();
        await Assert.That(await change.ApplyAsync(config, save: Ok)).IsTrue();
        config.ConnectionRules[0].LearnedDomains = ["late.test"];
        await Assert.That(await change.ApplyAsync(config, true, Ok)).IsFalse();
        await Assert.That(config.ConnectionRules[0].LearnedDomains?.Single()).IsEqualTo("late.test");
        var race = new RuleEdit(config, Rules("edit.test +vpn"));
        await Assert.That(await race.ApplyAsync(config, save: c =>
        {
            ConnectionRulesManager.ReplaceFromText(c, "other.test +direct");
            return Task.FromResult(-1);
        })).IsFalse();
        await Assert.That(config.ConnectionRules.Single().Target).IsEqualTo("other.test");
    }
}
