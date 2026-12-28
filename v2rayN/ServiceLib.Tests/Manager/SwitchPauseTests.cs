namespace ServiceLib.Tests.Manager;

public class SwitchPauseTests
{
    [Test]
    public async Task CancellingAWaitLeavesEveryProtectionInPlace()
    {
        var pause = new SwitchPause();
        pause.SetApps([new(1, AppRoute.Unknown), new(2, AppRoute.Unknown)]);
        using var cts = new CancellationTokenSource();
        var waiting = pause.WaitForReleaseAsync(cts.Token);
        cts.Cancel();
        try { await waiting.WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (OperationCanceledException) { }
        await Assert.That(waiting.IsCanceled).IsTrue();
        await Assert.That(pause.Current.Apps.Length).IsEqualTo(2);
        pause.Update(DateTimeOffset.UtcNow, manual: true, game: true);
        var second = pause.WaitForReleaseAsync();
        pause.SetApps([]);
        pause.Update(DateTimeOffset.UtcNow, manual: false);
        await Assert.That(second.IsCompleted).IsFalse();
        pause.Update(DateTimeOffset.UtcNow, game: false);
        await second.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Test]
    public async Task RulesAndSubscriptionShareOneGuardedRestartAndRecheckBeforeLoading()
    {
        var pause = new SwitchPause();
        int loads = 0;
        var batch = new ReloadBatch(TimeSpan.FromMilliseconds(50), guard =>
        {
            if (guard?.Invoke() == false) return Task.FromResult(false);
            loads++;
            return Task.FromResult(true);
        });
        var rules = batch.RequestAsync(pause.CaptureProfileGuard());
        var subscription = batch.RequestAsync(pause.CaptureProfileGuard());
        var applied = await Task.WhenAll(rules, subscription);
        await Assert.That(applied.All(ok => ok)).IsTrue();
        await Assert.That(loads).IsEqualTo(1);
        var pending = batch.RequestAsync(pause.CaptureProfileGuard());
        pause.SetApps([new(1, AppRoute.Unknown)]);
        pause.SetApps([]);
        await Assert.That(await pending).IsFalse();
        await Assert.That(loads).IsEqualTo(1);
        var invalid = batch.RequestAsync(() => false);
        var explicitSave = batch.RequestAsync();
        await Task.WhenAll(invalid, explicitSave);
        await Assert.That(await explicitSave).IsTrue();
        await Assert.That(loads).IsEqualTo(2);
    }

    [Test]
    public async Task ADeferredReloadCannotRestartTheCoreEvenAfterTheHoldEnds()
    {
        var pause = new SwitchPause();
        var before = pause.CaptureProfileGuard();
        await Assert.That(before()).IsTrue();
        pause.SetApps([new(1, AppRoute.Unknown)]);
        var during = pause.CaptureProfileGuard();
        await Assert.That(during()).IsFalse();
        pause.SetApps([]);
        var core = new CoreManager();
        await Assert.That(await core.TryLoadCore(null, null, before)).IsFalse();
        await Assert.That(await core.TryLoadCore(null, null, during)).IsFalse();
        await Assert.That(core.Progress).IsNull();
        await Assert.That(pause.CaptureProfileGuard()()).IsTrue();
        pause.Update(DateTimeOffset.UtcNow, game: true);
        await Assert.That(pause.CaptureProfileGuard()()).IsFalse();
        pause.Update(DateTimeOffset.UtcNow, manual: true, game: false);
        await Assert.That(pause.CaptureProfileGuard()()).IsFalse();
    }

    [Test]
    public async Task GameAndTimerAreIndependentAndEachChangeInvalidatesOldDecisions()
    {
        var pause = new SwitchPause();
        int changes = 0;
        pause.Changed += () => changes++;
        var now = DateTimeOffset.UtcNow;
        var manual = pause.Update(now, manual: true);
        await Assert.That(manual.Until).IsEqualTo(now.AddMinutes(30));
        await Assert.That(pause.Update(now.AddMinutes(29))).IsEqualTo(manual);
        pause.Update(now.AddMinutes(29), game: true);
        var expired = pause.Update(now.AddMinutes(30));
        await Assert.That(expired.Until).IsNull();
        await Assert.That(expired.Held).IsTrue();
        await Assert.That(pause.Update(now.AddMinutes(30), game: false).Held).IsFalse();
        await Assert.That(changes).IsEqualTo(4);
        var failover = new FailoverManager(pause);
        var config = new Config { AutoFailover = true, IndexId = "current" };
        var old = failover.Capture(config);
        pause.Update(now, manual: true);
        var held = failover.Capture(config);
        await Assert.That(failover.IsCurrent(config, held)).IsFalse();
        pause.Update(now, manual: false);
        await Assert.That(failover.IsCurrent(config, old)).IsFalse();
        await Assert.That(failover.IsCurrent(config, held)).IsFalse();
        await Assert.That(failover.IsCurrent(config, failover.Capture(config))).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task StartingAGameDuringSelectionProtectsTheRuleAndRestartsItsFailureCount(bool duringSelect)
    {
        var pause = new SwitchPause();
        var list = new RuleServerFailover.ListState("list", ["a", "b"]) { Pause = pause };
        var changes = new List<string>();
        bool play = true;
        Task<bool> Probe(string member)
        {
            if (member == "b" && play && !duringSelect) pause.Update(DateTimeOffset.UtcNow, game: true);
            return Task.FromResult(member == "b");
        }
        Task<bool> Select(string _, string member, CancellationToken token)
        {
            if (member == "b" && play && duringSelect) pause.Update(DateTimeOffset.UtcNow, game: true);
            changes.Add(member);
            return Task.FromResult(true);
        }
        Task<string?> Check() => RuleServerFailover.CheckAsync(list, Probe, Select);
        await Check();
        await Assert.That(await Check()).IsNull();
        await Assert.That(list.Current).IsEqualTo(0);
        await Assert.That(await Check()).IsNull();
        await Assert.That(string.Join(",", changes)).IsEqualTo(duringSelect ? "b,a" : "");
        play = false;
        pause.Update(DateTimeOffset.UtcNow, game: false);
        await Assert.That(await Check()).IsNull();
        await Assert.That(await Check()).IsEqualTo("b");
    }

    [Test]
    public async Task NetworkChangeInvalidatesPreviousRuleFailuresAndInFlightProbes()
    {
        var network = new NetworkResumeManager();
        var list = new RuleServerFailover.ListState("list", ["a", "b"]) { Network = network };
        bool change = true;
        int switches = 0;
        async Task<bool> Probe(string node)
        {
            if (node == "b" && change)
                await network.HandleChangeAsync(new Config(), true, false, _ => Task.CompletedTask,
                    () => "new-card", _ => Task.FromResult(true));
            return node == "b";
        }
        Task<string?> Check() => RuleServerFailover.CheckAsync(list, Probe, (_, _, _) =>
        {
            switches++;
            return Task.FromResult(true);
        });
        await Check();
        await Assert.That(await Check()).IsNull();
        await Assert.That(switches).IsEqualTo(0);
        change = false;
        await Assert.That(await Check()).IsNull();
        await Assert.That(await Check()).IsEqualTo("b");
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ReleasingPauseRechecksTheRevertedCandidate(bool releaseDuringSwitch)
    {
        var group = new ServiceBalancer.Group("pool", ServiceBalancer.Video, ["a", "b", "c"]) { Pinned = "a" };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var moves = new List<string?>();
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Hold(bool held) => group.Configure(ServiceCheckMode.Standard, false, held);
        var monitor = group.MonitorAsync(TimeSpan.Zero, () => true, async token =>
        {
            await ServiceBalancer.CheckAsync(group, (g, node, _) =>
                Task.FromResult((node ?? g.Pinned) == "b" ? 3 : 1), (_, node, _) =>
                {
                    moves.Add(node);
                    if (moves.Count == 1)
                    {
                        Hold(true);
                        if (releaseDuringSwitch) Hold(false);
                    }
                    return Task.CompletedTask;
                }, _ => { }, token, stop.Token);
            if (group.LastScore == 3) recovered.TrySetResult();
        }, _ => { }, stop.Token);
        try
        {
            if (!releaseDuringSwitch)
            {
                while (!group.CanCheck) await Task.Delay(1, stop.Token);
                await Assert.That(group.Pinned).IsEqualTo("a");
                await Assert.That(group.LastScore).IsEqualTo(1);
                Hold(false);
            }
            await recovered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await Assert.That(string.Join(",", moves)).IsEqualTo("b,a,b");
        }
        finally
        {
            stop.Cancel();
            try { await monitor; } catch (OperationCanceledException) { }
        }
    }

    [Test]
    [Arguments("held", "")]
    [Arguments("reserve", "")]
    [Arguments("switch", "b,a")]
    [Arguments("confirm", "b,a")]
    public async Task CheckWhileHeldCannotKeepAnUnverifiedGroupChange(string when, string expected)
    {
        var group = new ServiceBalancer.Group("pool", ServiceBalancer.General, ["a", "b"]) { Pinned = "a" };
        group.Configure(ServiceCheckMode.Manual, false, when == "held");
        var moves = new List<string?>();
        int probes = 0;
        void Hold() => group.Configure(ServiceCheckMode.Manual, false, true);
        await ServiceBalancer.CheckAsync(group, (g, node, _) =>
        {
            probes++;
            if (when == "reserve" && node != null || when == "confirm" && g.Pinned == "b") Hold();
            return Task.FromResult((node ?? g.Pinned) == "b" ? 7 : 3);
        }, (_, node, _) =>
        {
            if (when == "switch" && node == "b") Hold();
            moves.Add(node);
            return Task.CompletedTask;
        }, _ => { }, default);
        await Assert.That(group.Pinned).IsEqualTo("a");
        await Assert.That(string.Join(",", moves)).IsEqualTo(expected);
        if (when == "held") await Assert.That(probes).IsEqualTo(1);
        await Assert.That(group.Delay(false)).IsEqualTo(Timeout.InfiniteTimeSpan);
    }
}
