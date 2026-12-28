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
        await Assert.That(_apps.Read().Protected.Single()).IsEqualTo(number);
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
        await Assert.That(_apps.Read().Protected).IsEmpty();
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
            _pause.SetApps([new(1, AppRoute.Unknown)]);
            _pause.SetApps([new(1, new(AppPath.Web))]);
            await Assert.That(video.Delay(false)).IsEqualTo(TimeSpan.FromMinutes(2));
        }
        video.LastScore = 1;
        await Assert.That(video.Delay(false)).IsEqualTo(TimeSpan.Zero);
        video.LastScore = video.FullScore;
        _pause.SetApps([new(1, AppRoute.Unknown)]);
        _pause.SetApps([]);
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
                pause.SetApps([new(1, new(AppPath.Main))]);
                return Task.FromResult(true);
            }
        };
        var video = new ServiceBalancer.Group("test", ServiceBalancer.Video, ["first", "second"])
        {
            Pinned = "first", Pause = pause
        };
        pause.SetApps([new(1, new(AppPath.Web))]);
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
        await Assert.That(_pause.Current.Apps).IsEmpty();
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

    private ServiceBalancer.Group SplitRoutes()
    {
        var video = new ServiceBalancer.Group("PRIVATE-video", ServiceBalancer.Video, ["a", "b"]) { OnlyNetwork = "tcp" };
        _progress.Groups = [video, new("web", ServiceBalancer.General, ["a", "b"]) { OnlyNetwork = "udp" }];
        return video;
    }

    [Test]
    public async Task ThreeHoldsReleaseIndependentlyAndDoNotWakePendingWorkEarly()
    {
        SplitRoutes();
        _owners["third"] = new("third.exe", 30, 33);
        var call = Flow("call") with { chains = [Global.ProxyTag, "servers: call"] };
        var game = Flow("other", "tcp") with { chains = [Global.ProxyTag, "servers: game"] };
        var direct = Flow("third") with { chains = [Global.DirectTag] };
        Poll(call, game, direct);
        var ids = _apps.Read().Rows.ToDictionary(r => r.Owners.Single().Pid, r => r.Number);
        foreach (var id in ids.Values) await Assert.That(_apps.Protect(id)).IsTrue();
        var state = _pause.Current;
        var waiting = _pause.WaitForReleaseAsync();
        await Assert.That(state.Apps.Length).IsEqualTo(3);
        await Assert.That(state.Holds(CheckScope.Web) && state.Holds(CheckScope.Video)).IsTrue();
        await Assert.That(state.HoldsSelector("servers: game") && state.HoldsSelector("servers: call")).IsTrue();
        await Assert.That(state.HoldsSelector("servers: unrelated")).IsFalse();
        Poll(direct, call, game);
        await Assert.That(_pause.Current).IsEqualTo(state);
        await Assert.That(_apps.Protect(ids[10])).IsFalse();
        _apps.Release(ids[20]);
        await Assert.That(_pause.Current.Holds(CheckScope.Video)).IsFalse();
        await Assert.That(_pause.Current.Holds(CheckScope.Web)).IsTrue();
        await Assert.That(_apps.CanClose("other")).IsTrue();
        await Assert.That(_apps.CanClose("third") || _apps.CanClose("call")).IsFalse();
        Poll(call);
        await Assert.That(_apps.Read().Rows.Single(r => r.Number == ids[30]).Owners).IsEmpty();
        await Assert.That(_pause.Current.Holds(CheckScope.Video)).IsTrue();
        _exited.Add(Call);
        Poll(direct);
        await Assert.That(_apps.Read().Protected.Single()).IsEqualTo(ids[30]);
        await Assert.That(waiting.IsCompleted).IsFalse();
        _apps.Release(ids[30]);
        await waiting.WaitAsync(TimeSpan.FromSeconds(3));
        await Assert.That(_pause.Current.ProfileHeld).IsFalse();
    }

    [Test]
    [Arguments("idle")]
    [Arguments("send")]
    [Arguments("video")]
    [Arguments("direct")]
    [Arguments("web")]
    [Arguments("other")]
    [Arguments("both")]
    [Arguments("reset")]
    public async Task OnlyIncomingDataOnTheAppAndGroupThatChangedCounts(string kind)
    {
        var video = SplitRoutes();
        _owners["direct"] = _owners["web"] = Call;
        var media = Flow("call", "tcp") with { start = DateTime.UtcNow.AddSeconds(-20) };
        var direct = Flow("direct", "tcp") with { chains = [Global.DirectTag] };
        var web = Flow("web");
        var other = Flow("other", "tcp");
        Poll(media, direct, web, other);
        var app = _apps.Read().Rows.Single(r => r.Owners.Contains(Call)).Number;
        _history.Record(CheckEvent.Switched, video);
        Poll(media, direct, web, other);
        var count = kind is "video" or "both";
        Poll(media with { download = count ? 5000UL : kind == "reset" ? 1UL : media.download, upload = kind == "send" ? 55UL : media.upload },
            direct with { download = kind is "direct" or "both" ? 5000UL : direct.download },
            web with { download = kind == "web" ? 5000UL : web.download },
            other with { download = kind == "other" ? 5000UL : other.download });
        var row = _apps.Read().Rows.Single(r => r.Number == app);
        await Assert.That(row.Results[video.Scope].DataMs.HasValue).IsEqualTo(count);
        await Assert.That(_history.Snapshot().Count(e => e.Event == CheckEvent.PathReceived && e.App == app && e.Scope == video.Scope))
            .IsEqualTo(count ? 1 : 0);
        await Assert.That(CheckReport.PathResult(row, video.Scope).Contains(AppText.PathWaiting)).IsEqualTo(!count);
    }

    [Test]
    public async Task AReversionStartsANewWindowAndOnlyADeltaCanConfirmANewFlow()
    {
        var video = SplitRoutes();
        var a = Flow("call", "tcp") with { start = DateTime.UtcNow.AddSeconds(-10) };
        Poll(a);
        var number = _apps.Read().Rows.Single().Number;
        _history.Record(CheckEvent.Checked, video, number, elapsedMs: 42);
        Poll(a);
        Poll(a with { download = 4500 });
        await Assert.That(_history.Snapshot()[0].Event).IsEqualTo(CheckEvent.PathReceived);
        _history.Record(CheckEvent.Reverted, video);
        var fresh = a with { start = _history.Snapshot()[0].At.UtcDateTime.AddMilliseconds(1) };
        Poll(fresh);
        await Assert.That(_apps.Read().Rows.Single().Results[video.Scope].DataMs).IsNull();
        Poll(fresh with { download = 6000 });
        Poll(fresh with { download = 7000 });
        var entry = _history.Snapshot().Single(e => e.Event == CheckEvent.NewFlowReceived);
        await Assert.That(entry.App).IsEqualTo(number);
        await Assert.That(entry.ElapsedMs >= 0).IsTrue();
        var report = CheckReport.Build(_history, ServiceCheckMode.Standard, _progress);
        await Assert.That(report).Contains(string.Format(AppText.TimingMs, 42));
        await Assert.That(report).Contains(AppText.CheckAction(CheckEvent.NewFlowReceived));
        await Assert.That(report.Contains("PRIVATE") || report.Contains(".exe")).IsFalse();
        _apps.Reset();
        Poll(a);
        await Assert.That(_apps.Read().Rows.Single().Results).IsEmpty();
    }

    private static ConnectionItem Site(string flow, string host, string protocol = "tcp")
    {
        var item = Flow(flow, protocol);
        return item with { metadata = item.metadata! with { host = host }, start = DateTime.UtcNow.AddSeconds(-10) };
    }

    [Test]
    public async Task RecheckRejectsOtherServicesAndUnidentifiedTabsOnTheSameBrowserPath()
    {
        var video = SplitRoutes();
        _owners["tab"] = Call;
        var movie = Site("call", "r1.googlevideo.com.");
        var voice = Site("other", "discord.com", "udp");
        Poll(movie, voice);
        var browser = _apps.Read().Rows.Single(r => r.Owners.Contains(Call));
        _apps.Protect(_apps.Read().Rows.Single(r => r.Owners.Contains(Other)).Number);
        AppSessions.Action Plan() => _apps.Read().Plan(browser.Number, video.Scope, _pause.Current, browser.Owners, "youtube", true);
        await Assert.That(Plan()).IsEqualTo(AppSessions.Action.Recover);
        Poll(movie, voice, Site("tab", "www.twitch.tv"));
        await Assert.That(Plan()).IsEqualTo(AppSessions.Action.Shared);
        Poll(movie, voice, Site("tab", "PRIVATE.invalid"));
        await Assert.That(Plan()).IsEqualTo(AppSessions.Action.Shared);
        Poll(Site("call", "www.youtube.com"), voice);
        await Assert.That(Plan()).IsEqualTo(AppSessions.Action.None);
        Poll(movie with { metadata = movie.metadata! with { sniffHost = "discord.com" } }, voice);
        await Assert.That(Plan()).IsEqualTo(AppSessions.Action.None);
        Poll(movie with { metadata = movie.metadata! with { sniffHost = "www.youtube.com" } }, voice);
        await Assert.That(Plan()).IsEqualTo(AppSessions.Action.None);
        Poll(movie, voice);
        _apps.Protect(browser.Number);
        await Assert.That(Plan()).IsEqualTo(AppSessions.Action.Protected);
    }

    [Test]
    public async Task ServiceCardSeparatesHomepageFromMediaAndProtection()
    {
        SplitRoutes();
        var page = new ServiceStatus(ServiceHealth.Working, DateTime.Now, null, null, null, null);
        string Status() => ServiceLib.ViewModels.ServiceCenterViewModel.CardStatus(page, "youtube", _apps.Read());
        await Assert.That(Status()).IsEqualTo(AppText.CenterPageOk);
        var movie = Site("call", "r1.googlevideo.com");
        Poll(movie);
        await Assert.That(Status()).IsEqualTo(AppText.CenterWaiting);
        Poll(movie with { download = 8192 });
        await Assert.That(Status()).IsEqualTo(AppText.CenterReceived);
        _apps.Protect(_apps.Read().Rows.Single().Number);
        await Assert.That(Status()).IsEqualTo(AppText.Protected);
    }

    [Test]
    public async Task OnlyMediaDeltasConfirmAServiceRecoveryAndTheReportOmitsHosts()
    {
        var video = SplitRoutes();
        video.Session = _history;
        _owners["thumb"] = _owners["tab"] = Call;
        var movie = Site("call", "r1.googlevideo.com");
        var thumb = Site("thumb", "i.ytimg.com");
        var other = Site("tab", "twitch.tv");
        Poll(movie, thumb);
        var app = _apps.Read().Rows.Single().Number;
        var ready = video.WaitForNextAsync(false, default, TimeSpan.FromSeconds(10));
        await Assert.That(video.RequestRetry(true, new(app, () => true, "youtube", true))).IsTrue();
        await ready;
        video.Decision(CheckEvent.Switched);
        video.Measured(video.FullScore);
        video.CompleteCheck(true);
        Poll(movie, thumb, other);
        Poll(movie, thumb with { download = 5010 }, other with { download = 9000 });
        await Assert.That(_apps.Read().Rows.Single().Results[video.Scope].DataMs).IsNull();
        Poll(movie with { download = 8192 }, thumb, other);
        var events = _history.Snapshot();
        await Assert.That(events.First().Event).IsEqualTo(CheckEvent.PathReceived);
        await Assert.That(events.All(e => e.ServiceId == "youtube" && e.Attempt == events[^1].Sequence)).IsTrue();
        var timeline = CheckReport.ServiceHistory([], events);
        await Assert.That(timeline.Split("YouTube").Length).IsEqualTo(2);
        await Assert.That(timeline).Contains(AppText.CheckAction(CheckEvent.Switched));
        await Assert.That(timeline).Contains(AppText.CheckAction(CheckEvent.PathReceived));
        await Assert.That(timeline.Contains("PRIVATE") || timeline.Contains(".exe") || timeline.Contains("googlevideo.com")).IsFalse();
        var report = CheckReport.Build(_history, ServiceCheckMode.Standard, _progress);
        await Assert.That(report.Contains("PRIVATE") || report.Contains(".exe") || report.Contains("googlevideo.com")).IsFalse();
    }

    [Test]
    public async Task ASecondMediaSessionCannotConfirmAnEarlierInterruptedAttempt()
    {
        var video = SplitRoutes();
        video.Session = _history;
        _owners["page"] = Call;
        var movie = Site("call", "r1.googlevideo.com");
        var page = Site("page", "youtube.com");
        Poll(movie, page);
        var app = _apps.Read().Rows.Single().Number;
        var ready = video.WaitForNextAsync(false, default, TimeSpan.FromSeconds(10));
        await Assert.That(video.RequestRetry(true, new(app, () => true, "youtube", true))).IsTrue();
        await ready;
        video.Measured(video.FullScore);
        video.CompleteCheck(true);
        Poll(movie, page);
        await Assert.That(_apps.Read().Rows.Single().Results[video.Scope].Attributed).IsTrue();
        Poll(page);
        var replacement = movie with { start = DateTime.UtcNow };
        Poll(replacement, page);
        Poll(replacement with { download = 5010 }, page);
        await Assert.That(_apps.Read().Rows.Single().Results.ContainsKey(video.Scope)).IsFalse();
        await Assert.That(_history.Snapshot().Any(e => e.Event is CheckEvent.PathReceived or CheckEvent.NewFlowReceived)).IsFalse();
    }

    [Test]
    public async Task RecoveryRequiresAKnownExclusiveGroupAndHonorsBothProtections()
    {
        var video = SplitRoutes();
        var media = Flow("call", "tcp");
        var game = Flow("other");
        Poll(media, game);
        var app = _apps.Read().Rows.Single(r => r.Owners.Contains(Call)).Number;
        AppSessions.Action Plan() => _apps.Read().Plan(app, video.Scope, _pause.Current);
        await Assert.That(Plan()).IsEqualTo(AppSessions.Action.Recover);
        await Assert.That(_apps.Read().Plan(app, video.Scope, _pause.Current, [Call with { Started = 999 }]))
            .IsEqualTo(AppSessions.Action.None);
        Poll(media, game, Flow("unknown"));
        await Assert.That(Plan()).IsEqualTo(AppSessions.Action.Uncertain);
        var shared = Flow("other", "tcp") with { start = game.start.AddSeconds(1) };
        Poll(media, shared);
        await Assert.That(Plan()).IsEqualTo(AppSessions.Action.Shared);
        var other = _apps.Read().Rows.Single(r => r.Owners.Contains(Other)).Number;
        _apps.Protect(other);
        await Assert.That(Plan()).IsEqualTo(AppSessions.Action.Protected);
        Poll(media, game);
        await Assert.That(Plan()).IsEqualTo(AppSessions.Action.Recover);
        _apps.Protect(app);
        await Assert.That(Plan()).IsEqualTo(AppSessions.Action.Protected);
        _apps.Release();
        _progress.Groups = [new("v", ServiceBalancer.Video, ["a", "b"]), new("w", ServiceBalancer.General, ["a", "b"])];
        Poll(media);
        await Assert.That(Plan()).IsEqualTo(AppSessions.Action.Uncertain);
        _history.Record(CheckEvent.Switched, video);
        Poll(media);
        Poll(media with { download = 6000 });
        await Assert.That(_history.Snapshot()[0].Event).IsEqualTo(CheckEvent.Switched);
        _progress.Groups = [new("all", [.. ServiceBalancer.General, .. ServiceBalancer.Video], ["a", "b"])];
        Poll(media);
        await Assert.That(_apps.Read().Plan(app, CheckScope.Combined, _pause.Current)).IsEqualTo(AppSessions.Action.Shared);
    }

    [Test]
    [Arguments("unknown-at-change")]
    [Arguments("history-gap")]
    [Arguments("another-process")]
    [Arguments("path-changed")]
    public async Task MissingAttributionCannotTurnIntoAConfirmedRecoveryOnTheNextPoll(string cause)
    {
        var video = SplitRoutes();
        var media = Flow("call", "tcp");
        Poll(media);
        _history.Record(CheckEvent.Switched, video);
        if (cause == "unknown-at-change") Poll(media with { chains = [] });
        else Poll(media);
        if (cause == "history-gap")
            for (int i = 0; i <= CheckSession.Limit; i++) _history.Record(CheckEvent.Held);
        if (cause == "another-process")
        {
            _owners["call"] = Call with { Pid = 777 };
            media = media with { start = media.start.AddSeconds(1) };
        }
        if (cause == "path-changed") Poll(media with { chains = [Global.DirectTag] });
        Poll(media with { download = 4500 });
        Poll(media with { download = 5000 });
        await Assert.That(_history.Snapshot().Any(e => e.Event is CheckEvent.PathReceived or CheckEvent.NewFlowReceived)).IsFalse();
    }

    [Test]
    [Arguments("recover")]
    [Arguments("check")]
    [Arguments("shared")]
    [Arguments("failed-poll")]
    [Arguments("no-reserve")]
    [Arguments("changed-after")]
    [Arguments("worse")]
    public async Task AnAppRequestNeverChangesAnUnconfirmedRouteOrReleasesAPin(string scenario)
    {
        var commands = new List<string?>();
        var valid = true;
        var reviews = 0;
        var group = SplitRoutes();
        group.Pause = new()
        {
            Recheck = _ =>
            {
                reviews++;
                if (scenario == "shared") valid = false;
                return Task.FromResult(scenario != "failed-poll");
            }
        };
        group.Session = _history;
        group.Pinned = "a";
        group.Configure(ServiceCheckMode.Manual, false);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var wait = group.WaitForNextAsync(false, limit.Token);
        await Assert.That(group.RequestRetry(true, new(7, scenario == "check" ? null : () => valid))).IsTrue();
        await wait;
        int measurements = 0;
        await ServiceBalancer.CheckAsync(group, (g, node, _) =>
        {
            measurements++;
            if (scenario == "no-reserve") return Task.FromResult(0);
            if (node == null && scenario == "worse") return Task.FromResult(0);
            return Task.FromResult((node ?? g.Pinned) == "b" ? 3 : 1);
        }, (_, node, _) =>
        {
            commands.Add(node);
            if (scenario == "changed-after") valid = false;
            return Task.CompletedTask;
        }, _ => { }, limit.Token);
        await Assert.That(reviews).IsEqualTo(scenario is "check" or "no-reserve" ? 0 : 1);
        if (scenario == "check") await Assert.That(measurements).IsEqualTo(1);
        if (scenario == "recover") await Assert.That(commands.Single()).IsEqualTo("b");
        else if (scenario is "changed-after" or "worse") await Assert.That(commands.SequenceEqual(["b", "a"])).IsTrue();
        else await Assert.That(commands).IsEmpty();
        await Assert.That(group.Pinned).IsEqualTo(scenario == "recover" ? "b" : "a");
        var result = _history.Snapshot().Single(e => e.Event == CheckEvent.Checked);
        await Assert.That(result.App).IsEqualTo(7);
        await Assert.That(result.ElapsedMs >= 0).IsTrue();
        await Assert.That(result.Outcome).IsEqualTo(scenario switch
        {
            "recover" => CheckEvent.Switched,
            "check" => CheckEvent.AppCheckOnly,
            "shared" or "failed-poll" => CheckEvent.AppRecheckFailed,
            "changed-after" or "worse" => CheckEvent.Reverted,
            _ => CheckEvent.Checked
        });
        await Assert.That(_history.Snapshot().Any(e => e.Event == CheckEvent.AppRecheckFailed))
            .IsEqualTo(scenario is "shared" or "changed-after" or "failed-poll");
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
        _progress.Groups = [new("main", [.. ServiceBalancer.General, .. ServiceBalancer.Video], ["a", "b"])];
        Poll(a);
        _history.Record(CheckEvent.Switched, _progress.Groups[0]);
        Poll(a with { download = 5000 });
        await Assert.That(_history.Snapshot().Length).IsEqualTo(1);
        Poll(a with { download = 6000 });
        await Assert.That(_history.Snapshot()[0].Event).IsEqualTo(CheckEvent.PathReceived);
    }
}
