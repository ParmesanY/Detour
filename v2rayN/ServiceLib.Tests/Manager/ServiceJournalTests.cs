namespace ServiceLib.Tests.Manager;

public class ServiceJournalTests
{
    private static readonly ConnectionPreset Discord = ConnectionPresets.Services.Single(p => p.Id == "discord");

    private static ServiceProbeResult Sample(bool? success) =>
        new(success switch { true => ProbeStage.Complete, false => ProbeStage.Tunnel, _ => ProbeStage.LocalProxy },
            TimeSpan.FromMilliseconds(50));

    [Test]
    [Arguments(false, true, "wifi|1|2")]
    [Arguments(true, false, "wifi|1|2")]
    [Arguments(false, false, "wifi|3|4")]
    public async Task ReconnectInvalidatesDnsBeforeRebuildingConfig(bool slept, bool lost, string target)
    {
        var network = new NetworkResumeManager();
        var config = new Config { IndexId = "active", ResumeReconnect = false };
        Task Settle(CancellationToken _) => Task.CompletedTask;
        await network.HandleChangeAsync(config, false, false, Settle, () => "wifi|1|2", _ => Task.FromResult(true));
        var previous = network.NetworkGeneration;
        config.ResumeReconnect = true;
        int? generationAtReload = null;
        network.ReconnectRequested += _ => generationAtReload = network.NetworkGeneration;
        await network.HandleChangeAsync(config, slept, lost, Settle, () => target, _ => Task.FromResult(true));
        await Assert.That(generationAtReload).IsEqualTo(previous + 1);
        await network.HandleChangeAsync(config, false, false, Settle, () => target, _ => Task.FromResult(true));
        await Assert.That(network.NetworkGeneration).IsEqualTo(previous + 1);
    }

    [Test]
    [Arguments(false, true)]
    [Arguments(true, false)]
    public async Task ManualReconnectNeedsFreshDnsEvenIfAutoRecoverySkippedOrTimedOut(bool enabled, bool online)
    {
        var network = new NetworkResumeManager();
        var config = new Config { IndexId = "active", ResumeReconnect = enabled };
        var before = network.NetworkGeneration;
        network.ReconnectRequested += _ => Assert.Fail("Unexpected reconnect");
        await network.HandleChangeAsync(config, true, false, _ => Task.CompletedTask, () => null,
            _ => enabled ? Task.FromResult(online) : throw new InvalidOperationException());
        await Assert.That(network.NetworkGeneration).IsEqualTo(before + 1);
        await Assert.That(network.IsRecovering).IsFalse();
    }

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
    [Arguments("wifi|3|4", "wifi|3|4", true, 1)]
    [Arguments("eth|5|6", "eth|5|6", true, 1)]
    [Arguments("eth|5|6", "eth|5|6", false, 0)]
    [Arguments("eth|5|6", "wifi|1|2", true, 0)]
    [Arguments(null, null, true, 0)]
    public async Task AnAnswerFromThePreviousNetworkCannotTriggerAReload(
        string? during, string? final, bool newAnswer, int expected)
    {
        var network = new NetworkResumeManager();
        var config = new Config { IndexId = "active", ResumeReconnect = false };
        string? link = "wifi|1|2";
        await network.HandleChangeAsync(config, false, false, _ => Task.CompletedTask, () => link, _ => Task.FromResult(true));
        config.ResumeReconnect = true;
        int checks = 0, reloads = 0;
        network.ReconnectRequested += _ => reloads++;
        await network.HandleChangeAsync(config, true, false, _ => Task.CompletedTask, () => link, _ =>
        {
            link = ++checks == 1 ? during : final;
            return Task.FromResult(checks == 1 || newAnswer);
        });
        await Assert.That(checks).IsEqualTo(during == null ? 1 : 2);
        await Assert.That(reloads).IsEqualTo(expected);
        await Assert.That(network.NetworkGeneration).IsEqualTo(2);
        await Assert.That(network.IsRecovering).IsFalse();

        if (expected == 0)
        {
            await network.HandleChangeAsync(config, false, false, _ => Task.CompletedTask, () => "wifi|1|2",
                _ => Task.FromResult(true));
            await Assert.That(reloads).IsEqualTo(1);
        }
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
        await journal.CheckAsync(Discord, (_, _) => Task.FromResult(Sample(false)), default, config);
        await journal.CheckAsync(Discord, (_, _) => Task.FromResult(Sample(true)), default, config);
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
        await journal.CheckAsync(Discord, (_, _) => Task.FromResult(Sample(false)), default, config);
        await Assert.That(journal.Decisions()[0].Result).IsEqualTo(ServiceHealth.Unknown);
        await Assert.That(journal.Read("discord", DateTime.Now).Health).IsEqualTo(ServiceHealth.Unavailable);
    }

    [Test]
    public async Task ManualEditDuringWatchdogProbePreventsStaleSwitch()
    {
        var journal = new ServiceJournal();
        var config = new Config
        {
            ZapretItem = new() { Enabled = true },
            ConnectionRules = [new() { Target = "@discord", Mode = EConnectionMode.ZapretThenVpn }]
        };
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
        var reply = new TaskCompletionSource<ServiceProbeResult>();
        var config = new Config();
        var task = journal.CheckAsync(Discord, (_, _) => reply.Task, default, config);
        await Assert.That(journal.Read("discord", DateTime.Now).Health).IsEqualTo(ServiceHealth.Checking);
        await journal.CheckAsync(Discord, (_, _) => throw new InvalidOperationException(), default, config);
        journal.CoreReloaded();
        await journal.CheckAsync(Discord, (_, _) => Task.FromResult(Sample(null)), default, config);
        reply.SetResult(Sample(true));
        await task;
        await Assert.That(journal.Read("discord", DateTime.Now).Health).IsEqualTo(ServiceHealth.CoreOffline);
    }

    [Test]
    public async Task PinnedChecksKeepPartialFailuresSeparateAndDoNotSwitchProfiles()
    {
        var journal = new ServiceJournal();
        var config = new Config { IndexId = "active", PinnedServiceIds = ["discord", "youtube", "steam"] };
        var pending = new TaskCompletionSource<ServiceProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probeCount = 0;
        var check = journal.CheckPinnedAsync(config, (preset, _) =>
        {
            probeCount++;
            return preset.Id == "discord" ? pending.Task : Task.FromResult(Sample(preset.Id == "steam"));
        }, default);
        await Assert.That(probeCount).IsEqualTo(3);
        await Assert.That(journal.BatchHealth(config, DateTime.Now)).IsEqualTo(ServiceBatchHealth.Unknown);
        await Assert.That(journal.Read("discord", DateTime.Now).Health).IsEqualTo(ServiceHealth.Checking);
        await Assert.That(journal.Read("youtube", DateTime.Now).Health).IsEqualTo(ServiceHealth.Unavailable);
        await Assert.That(journal.Read("steam", DateTime.Now).Health).IsEqualTo(ServiceHealth.Working);
        await Assert.That(journal.Read("telegram", DateTime.Now).Health).IsEqualTo(ServiceHealth.Unknown);
        pending.SetResult(Sample(false));
        await check;
        await Assert.That(journal.BatchHealth(config, DateTime.Now)).IsEqualTo(ServiceBatchHealth.Partial);
        await Assert.That(journal.BatchHealth(config, DateTime.Now.AddMinutes(6))).IsEqualTo(ServiceBatchHealth.Unknown);
        await journal.CheckAsync(Discord, (_, _) => Task.FromResult(Sample(true)), default, config);
        await Assert.That(journal.BatchHealth(config, DateTime.Now)).IsEqualTo(ServiceBatchHealth.Unknown);
        await Assert.That(journal.Read("discord", DateTime.Now).Health).IsEqualTo(ServiceHealth.Working);
        await Assert.That(config.IndexId).IsEqualTo("active");
        await Assert.That(journal.Decisions().Count).IsEqualTo(0);
    }

    [Test]
    public async Task AllOfflineAndHttpFailuresAreDifferentAndAProfileChangeInvalidatesTheBatch()
    {
        var journal = new ServiceJournal();
        var config = new Config { IndexId = "active" };
        await journal.CheckPinnedAsync(config, (_, _) => Task.FromResult(Sample(null)), default);
        await Assert.That(journal.BatchHealth(config, DateTime.Now)).IsEqualTo(ServiceBatchHealth.CoreOffline);
        var http = new ServiceProbeResult(ProbeStage.HttpError, TimeSpan.FromSeconds(1), StatusCode: 503);
        await journal.CheckPinnedAsync(config, (p, _) => Task.FromResult(p.Id == "discord" ? http : Sample(false)), default);
        await Assert.That(journal.BatchHealth(config, DateTime.Now)).IsEqualTo(ServiceBatchHealth.HttpErrors);
        var pending = new TaskCompletionSource<ServiceProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var check = journal.CheckPinnedAsync(config, (_, _) => pending.Task, default);
        config.IndexId = "manual";
        pending.SetResult(Sample(true));
        await check;
        await Assert.That(journal.BatchHealth(config, DateTime.Now)).IsEqualTo(ServiceBatchHealth.Unknown);
        await Assert.That(journal.Read("discord", DateTime.Now).Probe).IsNull();
        await Assert.That(config.IndexId).IsEqualTo("manual");
    }

    [Test]
    public async Task ReturningToTheSameProfileCannotReviveAnOldCheck()
    {
        var journal = new ServiceJournal();
        var config = new Config { IndexId = "active" };
        var pending = new TaskCompletionSource<ServiceProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var check = journal.CheckAsync(Discord, (_, _) => pending.Task, default, config);
        config.IndexId = "other";
        config.IndexId = "active";
        pending.SetResult(Sample(true));
        await check;
        await Assert.That(journal.Read("discord", DateTime.Now).Health).IsEqualTo(ServiceHealth.Unknown);
    }

    [Test]
    public async Task CheckDurationOnlyShownForFreshSuccess()
    {
        var journal = new ServiceJournal();
        var config = new Config();
        await journal.CheckAsync(Discord, (_, _) => Task.FromResult(Sample(true)), default, config);
        var now = DateTime.Now;
        await Assert.That(journal.Read("discord", now).CheckDuration).IsNotNull();
        await Assert.That(journal.Read("discord", now + ServiceJournal.FreshFor + TimeSpan.FromSeconds(1)).CheckDuration).IsNull();
        var pending = new TaskCompletionSource<ServiceProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var check = journal.CheckAsync(Discord, (_, _) => pending.Task, default, config);
        await Assert.That(journal.Read("discord", now).CheckDuration).IsNull();
        pending.SetResult(Sample(false));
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
            Item("discord.gg", Global.DirectTag, 1) with { metadata = new() { host = "discord.gg", sniffHost = "youtu.be" } },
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
    public async Task SelectorReportsZapretOnlyForTheDirectLeg()
    {
        var journal = new ServiceJournal();
        var now = DateTime.Now;
        var config = new Config();
        var hybrid = new ConnectionItem
        {
            start = now, metadata = new() { host = "discord.com" },
            chains = [Global.DirectTag, ZapretWatchdog.SelectorPrefix + "test"]
        };
        journal.Observe(config, now, [hybrid]);
        await Assert.That(journal.Read("discord", now).Route).IsEqualTo(EConnectionMode.Zapret);
        now = now.AddSeconds(1);
        journal.Observe(config, now, [hybrid with { start = now, chains = ["n2-proxy-second", hybrid.chains[1]] }]);
        await Assert.That(journal.Read("discord", now).Route).IsEqualTo(EConnectionMode.Vpn);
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

    [Test]
    public async Task CenterKeepsExplicitPinsAndChecksUpToThreeAtOnce()
    {
        var config = new Config();
        string Pins() => string.Join(",", ServiceJournal.Pins(config).Select(p => p.Id));
        await Assert.That(Pins()).IsEqualTo("discord,youtube,telegram");
        config.PinnedServiceIds = ["telegram", "steam", "youtube"];
        await Assert.That(Pins()).IsEqualTo("telegram,steam,youtube");
        config.PinnedServiceIds = ["steam"];
        await Assert.That(Pins()).IsEqualTo("steam");
        config.PinnedServiceIds = [];
        await Assert.That(Pins()).IsEmpty();
        var journal = new ServiceJournal();
        await Assert.That(journal.BatchHealth(config, DateTime.Now)).IsEqualTo(ServiceBatchHealth.Unknown);
        config.PinnedServiceIds = ["steam", "youtube", "discord", "telegram", "twitch"];
        await Assert.That(Pins()).IsEqualTo("steam,youtube,discord,telegram,twitch");
        var pending = new TaskCompletionSource<ServiceProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        int started = 0;
        var check = journal.CheckPinnedAsync(config, (_, _) =>
        {
            Interlocked.Increment(ref started);
            return pending.Task;
        }, default);
        await Assert.That(started).IsEqualTo(3);
        await Assert.That(journal.Read("twitch", DateTime.Now).Health).IsEqualTo(ServiceHealth.Checking);
        pending.SetResult(Sample(true));
        await check;
        await Assert.That(started).IsEqualTo(5);
        await Assert.That(journal.BatchHealth(config, DateTime.Now)).IsEqualTo(ServiceBatchHealth.Working);
    }

    [Test]
    public async Task ReloadDiscardsQueuedPinnedChecksBeforeContactingTheirSites()
    {
        var config = new Config { PinnedServiceIds = ["discord", "youtube", "telegram", "steam"] };
        var journal = new ServiceJournal();
        var pending = new TaskCompletionSource<ServiceProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        var check = journal.CheckPinnedAsync(config, (_, _) =>
        {
            Interlocked.Increment(ref count);
            return pending.Task;
        }, default);
        journal.CoreReloaded();
        pending.SetResult(Sample(true));
        await check;
        await Assert.That(count).IsEqualTo(3);
        await Assert.That(journal.Read("steam", DateTime.Now).Health).IsEqualTo(ServiceHealth.Unknown);
    }

    [Test]
    public async Task OnlyKnownHostsAndSubdomainsCanLinkToASession()
    {
        await Assert.That(ServiceJournal.Match("r1---sn-1.GOOGLEVIDEO.com.")?.Id).IsEqualTo("youtube");
        await Assert.That(ServiceJournal.Match("discord.gg")?.Id).IsEqualTo("discord");
        foreach (var host in new string?[] { null, "discord.gg.bad", "fakediscord.gg", "x..discord.com", "https://x.discord.com", "a@b.discord.com", "x y.discord.com" })
            await Assert.That(ServiceJournal.Match(host)).IsNull();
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
