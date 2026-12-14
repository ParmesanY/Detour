namespace ServiceLib.Tests.Manager;

public class ServiceJournalTests
{
    private static readonly ConnectionPreset Discord = ConnectionPresets.Services.Single(p => p.Id == "discord");

    [Test]
    public async Task ResumeOnAnotherNetworkDiscardsPendingFailoverEvenWithSameServer()
    {
        var config = new Config { AutoFailover = true, IndexId = "active" };
        var failover = new FailoverManager();
        var pending = failover.Capture(config);
        var next = FailoverManager.PickNext([new("active", 10, 0), new("reserve", 20, 1)], config.IndexId, []);
        await Assert.That(next).IsEqualTo("reserve");
        await Assert.That(failover.IsCurrent(config, pending)).IsTrue();
        var network = new NetworkResumeManager();
        var fingerprint = "wifi|1|2";
        config.ResumeReconnect = false;
        Task Settle(CancellationToken _) => Task.CompletedTask;
        await network.HandleChangeAsync(config, false, false, Settle, () => fingerprint, _ => Task.FromResult(true));
        config.ResumeReconnect = true;
        network.RecoveryStarted += failover.NotifyReloaded;
        var reconnects = new List<bool>();
        network.ReconnectRequested += reconnects.Add;
        var slept = NetworkResumeManager.IsSleepGap(TimeSpan.FromSeconds(5), TimeSpan.FromHours(2));
        var internet = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var recovery = network.HandleChangeAsync(config, slept, true, _ =>
        {
            fingerprint = "eth|3|4";
            return Task.CompletedTask;
        }, () => fingerprint, _ => internet.Task);
        await Assert.That(network.IsRecovering).IsTrue();
        await Assert.That(failover.IsCurrent(config, pending)).IsFalse();
        await Assert.That(reconnects.Count).IsEqualTo(0);
        internet.SetResult(true);
        await recovery;
        await Assert.That(network.IsRecovering).IsFalse();
        await network.HandleChangeAsync(config, false, true, Settle, () => fingerprint, _ => Task.FromResult(true));
        await Assert.That(reconnects.Single()).IsTrue();
        var fresh = failover.Capture(config);
        await Assert.That(failover.IsCurrent(config, fresh)).IsTrue();
        config.IndexId = "manual";
        await Assert.That(failover.IsCurrent(config, fresh)).IsFalse();
    }

    [Test]
    public async Task OfflineAndManualChangeDuringRecoveryDoNotReloadOrLeaveFailoverPaused()
    {
        var config = new Config { IndexId = "active" };
        var network = new NetworkResumeManager();
        var reconnects = 0;
        network.ReconnectRequested += _ => reconnects++;
        await network.HandleChangeAsync(config, true, false, _ => Task.CompletedTask, () => "wifi", _ => Task.FromResult(false));
        await Assert.That(network.IsRecovering).IsFalse();
        await network.HandleChangeAsync(config, true, false, _ => Task.CompletedTask, () => "eth", _ =>
        {
            config.IndexId = "manual";
            return Task.FromResult(true);
        });
        await Assert.That(reconnects).IsEqualTo(0);
        await Assert.That(network.IsRecovering).IsFalse();
    }

    [Test]
    public async Task RepeatedFailureCreatesOneDecisionAndRechecksUpdateIt()
    {
        var journal = new ServiceJournal();
        var now = DateTime.Now;
        var works = false;
        var watcher = new ZapretWatchdog((_, _) => Task.FromResult(works), () => now, journal);
        var discord = new ConnectionRule { Target = "@discord", Mode = EConnectionMode.ZapretThenVpn };
        var other = new ConnectionRule { Target = "@youtube", Mode = EConnectionMode.Direct };
        List<ConnectionRule> rules = [discord, other];
        await watcher.CheckOnceAsync(rules);
        await Assert.That(journal.Decisions().Count).IsEqualTo(0);
        await watcher.CheckOnceAsync(rules);
        await watcher.CheckOnceAsync(rules);
        var config = new Config { ConnectionRules = rules };
        await journal.CheckAsync(Discord, (_, _) => Task.FromResult<bool?>(false), default, config);
        await journal.CheckAsync(Discord, (_, _) => Task.FromResult<bool?>(true), default, config);
        var entry = journal.Decisions().Single();
        await Assert.That(entry.ServiceId).IsEqualTo("discord");
        await Assert.That(entry.From).IsEqualTo(EConnectionMode.Zapret);
        await Assert.That(entry.To).IsEqualTo(EConnectionMode.Vpn);
        await Assert.That(entry.Result).IsEqualTo(ServiceHealth.Working);
        await Assert.That(other.FallbackActive).IsFalse();
        await Assert.That(journal.Read("discord", DateTime.Now.AddMinutes(6)).Health).IsEqualTo(ServiceHealth.Unknown);
        works = true;
        now = now.AddMinutes(10);
        await watcher.CheckOnceAsync(rules);
        await watcher.CheckOnceAsync(rules);
        await Assert.That(journal.Decisions().Count).IsEqualTo(2);
        await Assert.That(journal.Decisions()[0].To).IsEqualTo(EConnectionMode.Zapret);
        await Assert.That(journal.Decisions()[0].Result).IsEqualTo(ServiceHealth.Unknown);
        await Assert.That(journal.Decisions()[1]).IsEqualTo(entry);
        ConnectionRulesManager.ReplaceFromText(config, "full:discord.com +block\n@discord +zapret+vpn");
        await journal.CheckAsync(Discord, (_, _) => Task.FromResult<bool?>(false), default, config);
        await Assert.That(journal.Decisions()[0].Result).IsEqualTo(ServiceHealth.Unknown);
        await Assert.That(journal.Read("discord", DateTime.Now).Health).IsEqualTo(ServiceHealth.Unavailable);
    }

    [Test]
    public async Task ManualEditDuringWatchdogProbePreventsStaleSwitch()
    {
        var journal = new ServiceJournal();
        var config = new Config { ConnectionRules = [new() { Target = "@discord", Mode = EConnectionMode.ZapretThenVpn }] };
        var before = config.ConnectionRules;
        var watcher = new ZapretWatchdog((_, _) => Task.FromResult(false), () => DateTime.Now, journal);
        await watcher.CheckOnceAsync(before, activeConfig: config);
        ConnectionRulesManager.ReplaceFromText(config, "@discord +vpn");
        await watcher.CheckOnceAsync(before, activeConfig: config);
        await Assert.That(journal.Decisions().Count).IsEqualTo(0);
        await Assert.That(before[0].FallbackActive).IsFalse();
    }

    [Test]
    public async Task DuplicateChecksAndObsoleteAnswersCannotOverwriteNewerCheck()
    {
        var journal = new ServiceJournal();
        var reply = new TaskCompletionSource<bool?>();
        var config = new Config();
        var task = journal.CheckAsync(Discord, (_, _) => reply.Task, default, config);
        await Assert.That(journal.Read("discord", DateTime.Now).Health).IsEqualTo(ServiceHealth.Checking);
        await journal.CheckAsync(Discord, (_, _) => throw new InvalidOperationException(), default, config);
        journal.CoreReloaded();
        await journal.CheckAsync(Discord, (_, _) => Task.FromResult<bool?>(null), default, config);
        reply.SetResult(true);
        await task;
        await Assert.That(journal.Read("discord", DateTime.Now).Health).IsEqualTo(ServiceHealth.CoreOffline);
    }

    [Test]
    public async Task PinnedChecksKeepPartialFailuresSeparateAndDoNotSwitchProfiles()
    {
        var journal = new ServiceJournal();
        var config = new Config { IndexId = "active", PinnedServiceIds = ["discord", "youtube", "steam"] };
        var pending = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probeCount = 0;
        var check = journal.CheckPinnedAsync(config, (preset, _) =>
        {
            probeCount++;
            return preset.Id == "discord" ? pending.Task : Task.FromResult<bool?>(preset.Id == "steam");
        }, default);
        await Assert.That(probeCount).IsEqualTo(3);
        await Assert.That(journal.Read("discord", DateTime.Now).Health).IsEqualTo(ServiceHealth.Checking);
        await Assert.That(journal.Read("youtube", DateTime.Now).Health).IsEqualTo(ServiceHealth.Unavailable);
        await Assert.That(journal.Read("steam", DateTime.Now).Health).IsEqualTo(ServiceHealth.Working);
        await Assert.That(journal.Read("telegram", DateTime.Now).Health).IsEqualTo(ServiceHealth.Unknown);
        pending.SetResult(false);
        await check;
        await Assert.That(journal.Read("discord", DateTime.Now).Health).IsEqualTo(ServiceHealth.Unavailable);
        await Assert.That(config.IndexId).IsEqualTo("active");
        await Assert.That(journal.Decisions().Count).IsEqualTo(0);
    }

    [Test]
    public async Task CheckDurationOnlyShownForFreshSuccess()
    {
        var journal = new ServiceJournal();
        var config = new Config();
        await journal.CheckAsync(Discord, (_, _) => Task.FromResult<bool?>(true), default, config);
        var now = DateTime.Now;
        await Assert.That(journal.Read("discord", now).CheckDuration).IsNotNull();
        await Assert.That(journal.Read("discord", now + ServiceJournal.FreshFor + TimeSpan.FromSeconds(1)).CheckDuration).IsNull();
        var pending = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var check = journal.CheckAsync(Discord, (_, _) => pending.Task, default, config);
        await Assert.That(journal.Read("discord", now).CheckDuration).IsNull();
        pending.SetResult(false);
        await check;
        await Assert.That(journal.Read("discord", DateTime.Now).CheckDuration).IsNull();
    }

    [Test]
    public async Task LastRouteUsesDomainBoundaryAndStartTimeAndExpiresEvenIfStillOpen()
    {
        var journal = new ServiceJournal();
        var now = DateTime.Now;
        var config = new Config();
        ConnectionItem Item(string host, string tag, int age) => new()
        {
            start = now.AddSeconds(-age), metadata = new() { host = host }, chains = [tag],
        };
        var latest = Item("cdn.DISCORD.com", Global.ProxyTag, 2);
        journal.Observe(config, now, [latest, Item("discord.gg", Global.DirectTag, 10),
            Item("fakediscord.com", Global.DirectTag, 1), Item("discord.com", "dns-out", 0),
            Item("openai.com", Global.ProxyTag, 1)]);
        await Assert.That(journal.Read("discord", now).Route).IsEqualTo(EConnectionMode.Vpn);
        await Assert.That(journal.Read("discord", now).Health).IsEqualTo(ServiceHealth.Unknown);
        await Assert.That(journal.Read("openai", now).Route).IsNull();
        journal.Observe(config, now.AddMinutes(6), [latest]);
        await Assert.That(journal.Read("discord", now.AddMinutes(6)).Route).IsNull();
        journal.Observe(config, now, [Item("discord.com", "unknown", 0)]);
        await Assert.That(journal.Read("discord", now).Route).IsNull();
    }

    [Test]
    public async Task PinsUseOnlyDistinctBuiltInSitesAndJournalIsBounded()
    {
        var config = new Config { PinnedServiceIds = ["blocked", "torrent", "bogus", "steam", "steam", "discord"] };
        var pins = ServiceJournal.Pins(config);
        await Assert.That(string.Join(",", pins.Select(p => p.Id))).IsEqualTo("steam,discord,youtube");
        var journal = new ServiceJournal();
        var rule = new ConnectionRule { Target = "@discord", Mode = EConnectionMode.ZapretThenVpn };
        for (var i = 0; i <= ServiceJournal.Limit; i++)
        {
            rule.FallbackActive = !rule.FallbackActive;
            journal.Switched(rule, DateTime.Now);
        }
        await Assert.That(journal.Decisions().Count).IsEqualTo(ServiceJournal.Limit);
    }

    private static Config AutoRule()
    {
        var config = new Config { ConnectionRules = [new() { Target = "other.org" }] };
        SiteAutoFixPolicy.TryAppend(config, config.ConnectionRules, "example.org", [new MetadataItem()], EConnectionMode.Direct);
        return config;
    }

    [Test]
    public async Task UndoOnlyRemovesOriginalRuleAndKeepExcludesItFromAutoFix()
    {
        var config = AutoRule();
        var added = SiteAutoFixPolicy.AddedRules(config).Single();
        ConnectionRulesManager.ReplaceFromText(config, ConnectionRulesManager.ToText(config));
        await Assert.That(SiteAutoFixPolicy.TryReview(config, added, false)).IsTrue();
        await Assert.That(config.ConnectionRules!.Single().Target).IsEqualTo("other.org");
        config = AutoRule();
        added = SiteAutoFixPolicy.AddedRules(config).Single();
        await Assert.That(SiteAutoFixPolicy.TryReview(config, added, true)).IsTrue();
        await Assert.That(SiteAutoFixPolicy.TryReview(config, added, false)).IsFalse();
        await Assert.That(SiteAutoFixPolicy.CanProbe(config, "example.org", [new MetadataItem()])).IsFalse();
        await Assert.That(config.ConnectionRules!.Count).IsEqualTo(2);
    }

    [Test]
    public async Task FailedSaveRollsBackReviewWithoutOverwritingLaterManualEdits()
    {
        var config = AutoRule();
        var added = SiteAutoFixPolicy.AddedRules(config).Single();
        var ok = await SiteAutoFixPolicy.ReviewAndSaveAsync(config, added, true, _ => Task.FromResult(-1));
        await Assert.That(ok).IsFalse();
        await Assert.That(SiteAutoFixPolicy.AddedRules(config).Single()).IsEqualTo(added);
        await SiteAutoFixPolicy.ReviewAndSaveAsync(config, added, false, c =>
        {
            ConnectionRulesManager.ReplaceFromText(c, "example.org +block");
            return Task.FromResult(-1);
        });
        await Assert.That(config.ConnectionRules!.Single().Mode).IsEqualTo(EConnectionMode.Block);
    }

    [Test]
    public async Task BrowserAndTextEditsInvalidateUndoEvenIfModeIsUnchanged()
    {
        var config = AutoRule();
        var added = SiteAutoFixPolicy.AddedRules(config).Single();
        config.ConnectionRules = BrowserBridgeManager.SetSiteRule(config.ConnectionRules, added.Target, added.Mode);
        await Assert.That(SiteAutoFixPolicy.TryReview(config, added, false)).IsFalse();
        config = AutoRule();
        added = SiteAutoFixPolicy.AddedRules(config).Single();
        ConnectionRulesManager.ReplaceFromText(config, "other.org +vpn\nexample.org +vpn");
        await Assert.That(SiteAutoFixPolicy.TryReview(config, added, false)).IsFalse();
        await Assert.That(config.ConnectionRules!.Last().Mode).IsEqualTo(EConnectionMode.Vpn);
    }
}
