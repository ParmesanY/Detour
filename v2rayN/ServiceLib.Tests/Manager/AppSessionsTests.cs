using Direction = ServiceLib.Manager.AppSessions.Direction;

namespace ServiceLib.Tests.Manager;

public class AppSessionsTests
{
    private static readonly AppOwner Call = new(Path.Join("PRIVATE-1", "call.exe"), 10, 11);
    private static readonly AppOwner Other = new(Path.Join("PRIVATE-2", "call.exe"), 20, 22);
    private static ConnectionItem Flow(string id, string network = "udp") => new()
    {
        id = id, start = DateTime.UtcNow, upload = 10, download = 4096,
        metadata = new() { network = network, type = "Tun", host = "PRIVATE.example", destinationPort = "443" },
        rule = "PRIVATE-RULE", rulePayload = "PRIVATE-PAYLOAD", chains = [Global.ProxyTag]
    };

    private readonly CheckSession _history = new();
    private readonly SwitchPause _pause = new();
    private readonly HashSet<AppOwner> _exited = [];
    private readonly ConnectionProgress _progress = new("PRIVATE") { Phase = ConnectionProgress.Stage.Checking };
    private readonly AppSessions _apps;
    private readonly Dictionary<string, AppOwner> _owners = new() { ["call"] = Call, ["other"] = Other };
    public AppSessionsTests() => _apps = new(_pause, _history, _exited.Contains);
    private void Poll(params ConnectionItem[] flows) => _apps.Observe(flows, _progress, c => _owners.GetValueOrDefault(c.id!), () => true);

    [Test]
    public async Task SameFilenameAndOppositeDirectionsDoNotProveOneBidirectionalExchange()
    {
        _owners["two"] = Call;
        var a = Flow("call");
        var b = Flow("two");
        var other = Flow("other", "tcp");
        Poll(a, b, other);
        var row = _apps.Read().Rows.Single(r => r.Owners.Contains(Call));
        await Assert.That(row.Udp.All(d => d == Direction.New)).IsTrue();
        await Assert.That(_apps.Protect(row.Number)).IsTrue();
        await Assert.That(_apps.Read().Rows.Length).IsEqualTo(2);
        Poll(a with { upload = 15 }, b with { download = 4100 }, other);
        var held = _apps.Read().Rows[0];
        await Assert.That(held.Udp.SequenceEqual([Direction.Out, Direction.In])).IsTrue();
        await Assert.That(_apps.Read().Rows[1].Tcp.Single()).IsEqualTo(Direction.Idle);
        await Assert.That(_apps.CanClose("call")).IsFalse();
        await Assert.That(_apps.CanClose("other")).IsTrue();
        await Assert.That(_apps.CanClose("missing")).IsFalse();
        await Assert.That(_pause.Current.Holds(CheckScope.Video)).IsTrue();
        var report = CheckReport.Build(_history, ServiceCheckMode.Standard, _progress);
        await Assert.That(report).Contains($"#{row.Number}");
        await Assert.That(report).Contains(AppText.CheckAction(CheckEvent.AppReceived));
        await Assert.That(report.Contains("PRIVATE") || report.Contains(".exe")).IsFalse();
        Poll(a, b, other with { start = other.start.AddSeconds(1), download = 5000 });
        await Assert.That(_apps.Read().Rows[0].Udp.All(d => d == Direction.New)).IsTrue();
        await Assert.That(_apps.Read().Rows[1].Tcp.Single()).IsEqualTo(Direction.New);
    }

    [Test]
    public async Task MissingSamplesDoNotEndProtectionButVerifiedExitDoesNotTransferToANewProcess()
    {
        var a = Flow("call") with { chains = [Global.DirectTag] };
        Poll(a);
        var number = _apps.Read().Rows.Single().Number;
        await Assert.That(_apps.Protect(number)).IsTrue();
        await Assert.That(_pause.Current.ProfileHeld).IsTrue();
        await Assert.That(_pause.Current.Holds(CheckScope.Video)).IsFalse();
        Poll();
        await Assert.That(_pause.Current.Holds(CheckScope.Video)).IsTrue();
        Poll(a, Flow("unknown"));
        await Assert.That(_apps.Read().Unknown).IsEqualTo(1);
        await Assert.That(_pause.Current.HoldsSelector("any")).IsTrue();
        _apps.Reset();
        await Assert.That(_apps.Read().Protected).IsEqualTo(number);
        Poll(a);
        await Assert.That(_apps.Read().Rows.Single().Number).IsEqualTo(number);
        await Assert.That(_pause.Current.HoldsSelector("any")).IsFalse();
        _exited.Add(Call);
        _owners["call"] = Call with { Started = 42 };
        Poll(a with { start = a.start.AddSeconds(1) });
        await Assert.That(_pause.Current.ProfileHeld).IsFalse();
        await Assert.That(_apps.CanClose("call")).IsTrue();
        await Assert.That(_history.Snapshot()[0].Event).IsEqualTo(CheckEvent.AppExited);
        await Assert.That(_apps.Protect(number)).IsFalse();
        await Assert.That(_apps.Protect(_apps.Read().Rows.Single().Number)).IsTrue();
        _apps.Reset(disconnect: true);
        await Assert.That(_apps.Read().Protected).IsEqualTo(0);
    }

    [Test]
    public async Task IncompleteTunOrSelectorMetadataCannotProveAnIndependentRoute()
    {
        var a = Flow("call") with { chains = [Global.DirectTag] };
        Poll(a);
        await Assert.That(_apps.Protect(_apps.Read().Rows.Single().Number)).IsTrue();
        Poll(a, Flow("other") with { metadata = new() { type = "tun/secondary" } });
        await Assert.That(_apps.Read().Unknown).IsEqualTo(1);
        await Assert.That(_pause.Current.Holds(CheckScope.Video)).IsTrue();
        Poll(a with { chains = ["servers: voice", ZapretWatchdog.SelectorPrefix + "call"] });
        await Assert.That(_pause.Current.Holds(CheckScope.Video)).IsTrue();

        var lists = new RuleServerFailover();
        lists.Start(new Dictionary<string, List<string>> { ["servers: voice"] = ["a", "b"] });
        try
        {
            await Assert.That(lists.IsMember("b", ["b", "servers: voice"])).IsTrue();
            await Assert.That(lists.IsMember("b", ["b"])).IsFalse();
            await Assert.That(lists.IsMember("b", ["b", "servers: other"])).IsFalse();
        }
        finally { lists.Stop(); }
    }

    [Test]
    public async Task ReboundUdpSocketCannotHandAProtectedFlowToAnotherApp()
    {
        var call = Flow("call");
        Poll(call);
        await Assert.That(_apps.Protect(_apps.Read().Rows.Single().Number)).IsTrue();
        _owners["call"] = Other;
        Poll(call);
        Poll(call);
        await Assert.That(_apps.Read().Unknown).IsEqualTo(1);
        await Assert.That(_apps.CanClose("call")).IsFalse();
        await Assert.That(_pause.Current.HoldsSelector("any")).IsTrue();
        Poll(call with { start = call.start.AddSeconds(5) });
        await Assert.That(_apps.CanClose("call")).IsTrue();
    }

    [Test]
    public async Task TransientUnknownFlowsDoNotKeepRecheckingAHealthyGroup()
    {
        var video = new ServiceBalancer.Group("video", ServiceBalancer.Video, ["a", "b"]) { Pause = _pause };
        _pause.Changed += () => video.Configure(ServiceCheckMode.Standard, false, _pause.Current.Holds(video.Scope));
        await ServiceBalancer.CheckAsync(video, (_, _, _) => Task.FromResult(video.FullScore),
            (_, _, _) => throw new InvalidOperationException(), _ => { }, default);
        for (int i = 0; i < 3; i++)
        {
            _pause.Protect(new(1, AppRoute.Unknown));
            _pause.Protect(new(1, new(AppPath.Web)));
            await Assert.That(video.Delay(false)).IsEqualTo(TimeSpan.FromMinutes(2));
        }
        video.LastScore = 1;
        await Assert.That(video.Delay(false)).IsEqualTo(TimeSpan.Zero);
        video.LastScore = video.FullScore;
        _pause.Protect(new(1, AppRoute.Unknown));
        _pause.Protect(null);
        await Assert.That(video.Delay(false)).IsEqualTo(TimeSpan.Zero);
    }

    [Test]
    public async Task LastRouteReviewRejectsAnAppThatStartsSharingVideoBetweenPolls()
    {
        int reviews = 0;
        SwitchPause pause = null!;
        pause = new()
        {
            Recheck = _ =>
            {
                reviews++;
                pause.Protect(new(1, new(AppPath.Main)));
                return Task.FromResult(true);
            }
        };
        var video = new ServiceBalancer.Group("test", ServiceBalancer.Video, ["first", "second"])
        {
            Pinned = "first", Pause = pause
        };
        pause.Protect(new(1, new(AppPath.Web)));
        int selections = 0;
        await ServiceBalancer.CheckAsync(video, (_, node, _) => Task.FromResult(node == "second" ? 3 : 1),
            (_, _, _) => { selections++; return Task.CompletedTask; }, _ => { }, default);
        await Assert.That(reviews).IsEqualTo(1);
        await Assert.That(selections).IsEqualTo(0);
        await Assert.That(video.Pinned).IsEqualTo("first");
        await Assert.That(pause.Current.Holds(CheckScope.Video)).IsTrue();
    }

    [Test]
    public async Task HeldDiagnosticsCannotSwitchWhenReleasedWhileWaitingForTheWorker()
    {
        var group = new ServiceBalancer.Group("video", ServiceBalancer.Video, ["first", "second"]) { Pinned = "first" };
        group.Configure(ServiceCheckMode.Manual, false, true);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var wait = group.WaitForNextAsync(false, limit.Token);
        await Assert.That(group.RequestRetry(true)).IsTrue();
        group.Configure(ServiceCheckMode.Manual, false, false);
        await wait;
        int calls = 0;
        await ServiceBalancer.CheckAsync(group, (_, _, _) => Task.FromResult(++calls == 1 ? 1 : 3),
            (_, _, _) => throw new InvalidOperationException(), _ => { }, limit.Token);
        await Assert.That(calls).IsEqualTo(1);
        await Assert.That(group.Pinned).IsEqualTo("first");
    }

    [Test]
    public async Task RuleWatchdogHonorsTheGuardDuringAProbeAndDuringASelection()
    {
        var rule = new ConnectionRule { Target = "example.org", Mode = EConnectionMode.ZapretThenVpn, FallbackActive = true };
        const string selector = "detour-zapret-call";
        var a = Flow("call") with { chains = [Global.ProxyTag, selector] };
        Poll(a);
        int number = _apps.Read().Rows.Single().Number;
        int probes = 0;
        var selections = new List<string>();
        var watchdog = new ZapretWatchdog((_, _) =>
        {
            if (++probes == 2) _apps.Protect(number);
            return Task.FromResult(true);
        }, () => DateTime.Now, select: (_, node, _) =>
        {
            selections.Add(node);
            if (selections.Count == 1) _apps.Protect(number);
            return Task.FromResult(true);
        })
        {
            Selectors = new Dictionary<string, (string, string)> { [rule.Id] = (selector, Global.ProxyTag) },
            Pause = _pause
        };
        for (int i = 0; i < 3; i++) await watchdog.CheckOnceAsync([rule]);
        await Assert.That(probes).IsEqualTo(2);
        await Assert.That(selections).IsEmpty();
        _apps.Release();
        await watchdog.CheckOnceAsync([rule]);
        await watchdog.CheckOnceAsync([rule]);
        await Assert.That(selections.SequenceEqual([Global.DirectTag, Global.ProxyTag])).IsTrue();
        await Assert.That(rule.FallbackActive).IsTrue();
    }

    [Test]
    public async Task MultiProcessAppStaysHeldUntilTheLastOwnerExits()
    {
        var child = Call with { Pid = 74 };
        _owners["child"] = child;
        Poll(Flow("child"), Flow("call"));
        await Assert.That(_apps.Protect(_apps.Read().Rows.Single().Number)).IsTrue();
        _exited.Add(Call);
        Poll(Flow("child"));
        await Assert.That(_apps.CanClose("child")).IsFalse();
        _exited.Add(child);
        Poll();
        await Assert.That(_pause.Current.App).IsNull();
    }

    [Test]
    public async Task GuardIsScopedByRealRoutingConstraintsAndRecheckedBeforeSwitch()
    {
        var video = new ServiceBalancer.Group("video", ServiceBalancer.Video, ["a", "b"]) { Pinned = "a", OnlyNetwork = "tcp" };
        _progress.Groups = [video];
        void Configure() => video.Configure(ServiceCheckMode.Standard, false, _pause.Current.Holds(video.Scope));
        _pause.Changed += Configure;
        var a = Flow("call");
        Poll(a);
        await Assert.That(_apps.Protect(_apps.Read().Rows.Single().Number)).IsTrue();
        await Assert.That(_pause.Current.Holds(CheckScope.Web)).IsTrue();
        await Assert.That(video.Held).IsFalse();
        int commands = 0;
        Task Check(bool change) => ServiceBalancer.CheckAsync(video, (g, node, _) =>
        {
            if (change && node != null) Poll(a with { chains = [] });
            return Task.FromResult((node ?? g.Pinned) == "b" ? 3 : 1);
        }, (_, _, _) => { commands++; return Task.CompletedTask; }, _ => { }, default);
        await Check(true);
        await Assert.That(commands).IsEqualTo(0);
        await Assert.That(video.Held).IsTrue();
        Poll(a);
        await Check(false);
        await Assert.That(video.Pinned).IsEqualTo("b");
        await Assert.That(commands).IsEqualTo(1);
        var config = new Config { AutoFailover = true, IndexId = "active" };
        var failover = new FailoverManager(_pause);
        await Assert.That(failover.IsCurrent(config, failover.Capture(config))).IsFalse();
        _pause.Update(DateTimeOffset.UtcNow, game: true);
        await Assert.That(video.Held).IsTrue();
        _apps.Release();
        await Assert.That(video.Held).IsTrue();
    }

    [Test]
    public async Task OnlyTheMatchedRuleIsHeldAndOldFailuresCannotMoveItAfterRelease()
    {
        var a = Flow("call") with { chains = [Global.ProxyTag, "servers: call"] };
        Poll(a);
        var list = new RuleServerFailover.ListState("servers: call", ["a", "b"]) { Pause = _pause };
        var other = new RuleServerFailover.ListState("servers: browser", ["a", "b"]) { Pause = _pause };
        Task<string?> Check(RuleServerFailover.ListState target) => RuleServerFailover.CheckAsync(target,
            n => Task.FromResult(n == "b"), (_, _, _) => Task.FromResult(true));
        await Check(list);
        await Assert.That(_apps.Protect(_apps.Read().Rows.Single().Number)).IsTrue();
        await Assert.That(await Check(list)).IsNull();
        await Check(other);
        await Assert.That(await Check(other)).IsEqualTo("b");
        _apps.Release();
        await Assert.That(await Check(list)).IsNull();
        await Assert.That(await Check(list)).IsEqualTo("b");
    }

    [Test]
    public async Task DuplicateIdsAndStaleOrUnidentifiedPollsCannotBecomeAppEvidence()
    {
        var a = Flow("call");
        Poll(a, a, Flow("other") with { metadata = new() { network = "tcp", type = "Socks" } });
        await Assert.That(_apps.Read().Rows).IsEmpty();
        await Assert.That(_progress.Times.AppMs).IsEqualTo(-1L);
        _apps.Observe([a], _progress, _ => Call, () => false);
        await Assert.That(_apps.Read().Rows).IsEmpty();
        _owners["call"] = Call with { Pid = 0 };
        Poll(a);
        await Assert.That(_apps.Protect(_apps.Read().Rows.Single().Number)).IsFalse();
        await Assert.That(_apps.Read().Rows.Single().CanProtect).IsFalse();
    }

    [Test]
    public async Task RouteEvidenceAndApplicationDataHaveSeparateClocksAndDiscardThePreviousNetwork()
    {
        var first = _progress.Times;
        first.Port();
        _progress.Availability(new(12, Global.None), first);
        await Assert.That(first.RouteMs >= first.PortMs && first.PortMs >= 0).IsTrue();
        await Assert.That(first.AppMs).IsEqualTo(-1L);
        var a = Flow("call");
        Poll(a);
        await Assert.That(first.AppMs >= 0).IsTrue();
        _apps.Reset();
        _progress.Times = new();
        _progress.Availability(new(1, "(TEST) 192.0.2.1"), first);
        await Assert.That(_progress.Result).IsEqualTo(ConnectionProgress.Evidence.Pending);
        a = a with { start = DateTime.UtcNow.AddDays(-1) };
        Poll(a);
        await Assert.That(_progress.Times.AppMs).IsEqualTo(-1L);
        Poll(a with { download = 5000, upload = 20 });
        await Assert.That(_progress.Times.AppMs >= 0).IsTrue();
        await Assert.That(_progress.Times.RouteMs).IsEqualTo(-1L);
        await Assert.That(_apps.Read().Rows.Single().Udp.Single()).IsEqualTo(Direction.Both);
    }

    [Test]
    public async Task AReusedIdStartsANewWatchAndTheFirstPollAfterSwitchIsNotProof()
    {
        var w = new StallWatchManager.Detector();
        var a = Flow("call");
        var s = StallWatchManager.ToSample(a);
        var now = DateTime.Now;
        w.Observe(now, [s]);
        w.Observe(now.AddSeconds(5), [s with { Upload = 20 }]);
        await Assert.That(w.Observe(now.AddSeconds(30), [s with { Upload = 40, Start = now.AddSeconds(29) }])).IsEmpty();
        Poll(a);
        _history.Record(CheckEvent.Switched, new("main", ServiceBalancer.Video, ["a", "b"]));
        Poll(a with { download = 5000 });
        await Assert.That(_history.Snapshot().Length).IsEqualTo(1);
        Poll(a with { download = 6000 });
        await Assert.That(_history.Snapshot()[0].Event).IsEqualTo(CheckEvent.AppReceived);
    }
}
