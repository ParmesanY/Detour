namespace ServiceLib.Tests.Common;

public class NetworkChecksTests
{
    private static ServiceBalancer.Group Web() => new("web", ServiceBalancer.General, ["a", "b", "c", "d"], true)
    {
        Session = new()
    };

    [Test]
    public async Task OldProfilesUseTheOriginalIntervalAndUserChoiceSurvivesSaving()
    {
        var config = JsonUtils.Deserialize<Config>("""{"IndexId":"preserve-me","AutoFailover":true}""")!;
        await Assert.That(config.ServiceChecks).IsEqualTo(ServiceCheckMode.Standard);
        foreach (var mode in Enum.GetValues<ServiceCheckMode>())
        {
            config.ServiceChecks = mode;
            var saved = JsonUtils.Deserialize<Config>(JsonUtils.Serialize(config, true, true))!;
            await Assert.That(saved.ServiceChecks).IsEqualTo(mode);
            await Assert.That(saved.IndexId).IsEqualTo(config.IndexId);
            await Assert.That(saved.AutoFailover).IsTrue();
        }
        config.ServiceChecks = (ServiceCheckMode)42;
        await Assert.That(config.ServiceChecks).IsEqualTo(ServiceCheckMode.Standard);
    }

    private sealed class ReserveHandler(string failure) : HttpMessageHandler
    {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var call = Interlocked.Increment(ref Calls);
            bool missing = (request.RequestUri!.AbsolutePath == "/second" || failure == "both") && call <= 2;
            if (missing && failure is "transport" or "moved" or "twice") throw new IOException();
            if (call > 2 && (failure == "moved" && request.RequestUri.AbsolutePath == "/first"
                || failure == "twice" && request.RequestUri.AbsolutePath == "/second")) throw new IOException();
            if (missing && failure == "timeout") throw new TimeoutException();
            var response = new HttpResponseMessage(missing && failure == "limit" ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK)
            {
                Content = new StringContent(missing ? "x" : "ok")
            };
            response.Content.Headers.ContentType = new(missing && failure == "content" ? "text/html" : "text/plain");
            return Task.FromResult(response);
        }
    }

    [Test]
    [Arguments("transport")]
    [Arguments("partial")]
    [Arguments("both")]
    [Arguments("live")]
    [Arguments("timeout")]
    [Arguments("limit")]
    [Arguments("content")]
    [Arguments("stale")]
    [Arguments("diagnostic")]
    [Arguments("automatic")]
    public async Task OnlyAnExplicitRecoveryMayRetryOneDroppedReserveResponse(string scenario)
    {
        var group = new ServiceBalancer.Group("test",
            [new("https://probe.test/first", 2, "text/plain"), new("https://probe.test/second", 2, "text/plain")],
            ["a", "b"]) { Session = new() };
        group.Configure(ServiceCheckMode.Manual, false);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        if (scenario != "automatic")
        {
            var waiting = group.WaitForNextAsync(false, limit.Token);
            await Assert.That(group.RequestRetry(true, new(9, scenario == "diagnostic" ? null : () => scenario != "stale"))).IsTrue();
            await waiting;
        }
        bool retry = scenario is "transport" or "partial";
        var handler = new ReserveHandler(scenario);
        using var client = new HttpClient(handler);
        var score = await BalanceChannel.MeasureTargetsAsync(client, group, scenario != "live", limit.Token);
        await Assert.That(handler.Calls).IsEqualTo(retry ? 3 : 2);
        await Assert.That(score).IsEqualTo(retry ? 3 : scenario == "both" ? 0 : 1);
        await Assert.That(group.Session.Snapshot().Count(e => e.Event == CheckEvent.AppProbeRetry && e.App == 9)).IsEqualTo(retry ? 1 : 0);
        if (retry)
        {
            handler.Calls = 0;
            await Assert.That(await BalanceChannel.MeasureTargetsAsync(client, group, true, limit.Token)).IsEqualTo(1);
            await Assert.That(handler.Calls).IsEqualTo(2);
        }
    }

    [Test]
    [Arguments("transport")]
    [Arguments("moved")]
    [Arguments("twice")]
    [Arguments("used")]
    [Arguments("stale")]
    [Arguments("partial")]
    [Arguments("timeout")]
    [Arguments("limit")]
    [Arguments("content")]
    public async Task SwitchConfirmationRequiresOneCompleteLivePass(string scenario)
    {
        var group = new ServiceBalancer.Group("test",
            [new("https://probe.test/first", 2, "text/plain"), new("https://probe.test/second", 2, "text/plain")],
            ["a", "b"]) { Pinned = "a", Session = new(), Pause = new() { Recheck = _ => Task.FromResult(true) } };
        group.Configure(ServiceCheckMode.Manual, false);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ready = true;
        var waiting = group.WaitForNextAsync(false, limit.Token);
        await Assert.That(group.RequestRetry(true, new(9, () => ready))).IsTrue();
        await waiting;
        var handler = new ReserveHandler(scenario is "used" or "stale" ? "transport" : scenario);
        using var live = new HttpClient(handler);
        using var reserve = new HttpClient(new ReserveHandler("transport"));
        var switches = new List<string?>();
        await ServiceBalancer.CheckAsync(group, (g, node, token) =>
        {
            if (node != null) return scenario == "used"
                ? BalanceChannel.MeasureTargetsAsync(reserve, g, true, token) : Task.FromResult(3);
            if (g.Pinned == "a") return Task.FromResult(1);
            if (scenario == "stale") ready = false;
            return BalanceChannel.MeasureTargetsAsync(live, g, false, token);
        }, (_, node, _) =>
        {
            switches.Add(node);
            return Task.CompletedTask;
        }, _ => { }, limit.Token);

        var repeat = scenario is "transport" or "moved" or "twice";
        await Assert.That(handler.Calls).IsEqualTo(repeat ? 4 : 2);
        await Assert.That(group.Session.Snapshot().Count(e => e.Event == CheckEvent.AppProbeRetry))
            .IsEqualTo(repeat || scenario == "used" ? 1 : 0);
        await Assert.That(group.Request!.Verifying).IsFalse();
        if (scenario == "transport") await Assert.That(switches.Single()).IsEqualTo("b");
        else await Assert.That(switches.SequenceEqual(["b", "a"])).IsTrue();
    }

    private sealed class FailingHandler(Exception error) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromException<HttpResponseMessage>(error);
    }

    private sealed class InterruptedBody(CancellationTokenSource stop) : MemoryStream(new byte[512])
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position > 0) stop.Cancel();
            return base.ReadAsync(buffer, token);
        }
    }

    private sealed class PartialHandler(CancellationTokenSource stop) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new InterruptedBody(stop)) };
            response.Content.Headers.ContentType = new("text/html");
            return Task.FromResult(response);
        }
    }

    [Test]
    public async Task CancellationPreservesOnlyBytesAlreadyReadAndIsNotReportedAsTimeout()
    {
        using var stop = new CancellationTokenSource();
        using var client = new HttpClient(new PartialHandler(stop));
        var session = new CheckSession();
        try
        {
            await BalanceChannel.ReadAsync(client, ServiceBalancer.General[0], stop.Token, session);
            Assert.Fail("Stopped read should cancel the round");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        await Assert.That(session.Bytes).IsEqualTo(512L);
    }

    [Test]
    public async Task OnlyExplicitNameResolutionFailuresAreReportedAsDns()
    {
        var session = new CheckSession();
        (Exception Error, CheckFailure Expected)[] cases =
        [
            (new HttpRequestException(HttpRequestError.NameResolutionError), CheckFailure.Dns),
            (new HttpRequestException(HttpRequestError.ProxyTunnelError), CheckFailure.Transport),
            (new TimeoutException(), CheckFailure.Timeout),
            (new IOException("DNS timeout"), CheckFailure.Transport)
        ];
        foreach (var (error, expected) in cases)
        {
            using var client = new HttpClient(new FailingHandler(error));
            var result = await BalanceChannel.ReadAsync(client, ServiceBalancer.General[0], default, session);
            await Assert.That(result.Failure).IsEqualTo(expected);
        }
        await Assert.That(session.Bytes).IsEqualTo(0L);
    }

    [Test]
    public async Task EconomySlowsDownOnlyAfterThreeCompleteChecksAndResetsOnFailure()
    {
        var group = Web();
        group.Configure(ServiceCheckMode.Economy, false);
        var score = 7;
        async Task Check() => await ServiceBalancer.CheckAsync(group, (_, _, _) => Task.FromResult(score),
            (_, _, _) => throw new InvalidOperationException(), _ => { }, default);
        await Check();
        await Check();
        await Assert.That(group.Delay(false)).IsEqualTo(TimeSpan.FromMinutes(2));
        await Check();
        await Assert.That(group.Delay(false)).IsEqualTo(TimeSpan.FromMinutes(4));
        group.Configure(ServiceCheckMode.Standard, false);
        await Assert.That(group.Delay(false)).IsEqualTo(TimeSpan.FromMinutes(2));
        group.Configure(ServiceCheckMode.Economy, false);
        var previous = group.LastSuccess;
        await Assert.That(previous).IsNotNull();
        score = 0;
        await Check();
        await Assert.That(group.LastSuccess).IsEqualTo(previous);
        await Assert.That(group.Delay(false)).IsEqualTo(TimeSpan.FromMinutes(2));
        await Assert.That(group.Tested).IsEqualTo(3);
        await Assert.That(group.Delay(true)).IsEqualTo(TimeSpan.FromSeconds(10));
        score = 7;
        await Check();
        await Assert.That(group.Delay(false)).IsEqualTo(TimeSpan.FromMinutes(2));
    }

    [Test]
    public async Task NativeSuccessWithoutAUniqueExitDoesNotClaimNodeCoverage()
    {
        var group = Web();
        group.Measured(group.FullScore);
        var expected = string.Format(AppText.ChecksUnknownNode, group.Candidates.Length);
        group.Session!.Record(CheckEvent.Checked, group);
        await Assert.That(CheckReport.Details(group)).Contains(expected);
        await Assert.That(CheckReport.History(group.Session)).Contains(expected);
        group.Observed = "a";
        group.Measured(group.FullScore);
        await Assert.That(CheckReport.Details(group)).Contains(string.Format(AppText.ChecksNodes, 1, 4));
    }

    [Test]
    public async Task FinishOnePassWithoutProbingTheSameNodeTwice()
    {
        var group = Web();
        var nodes = new List<string>();
        Task Check() => ServiceBalancer.CheckAsync(group, (_, node, _) =>
        {
            if (node != null) nodes.Add(node);
            return Task.FromResult(0);
        }, (_, _, _) => throw new InvalidOperationException(), _ => { }, default);
        await Check();
        await Assert.That(CheckReport.Summary(group)).IsEqualTo(AppText.ChecksIncomplete);
        await Check();
        await Assert.That(string.Join("", nodes)).IsEqualTo("abcd");
        await Assert.That(group.Tested).IsEqualTo(4);
        await Assert.That(CheckReport.Summary(group)).IsEqualTo(string.Format(AppText.ChecksPassed, 0, 3));
        await Check();
        await Assert.That(group.Tested).IsEqualTo(3);
        await Assert.That(group.Session!.Snapshot().Length).IsEqualTo(3);
    }

    [Test]
    public async Task ManualAllowsOneGroupAtATimeWithoutSchedulingBackgroundProbes()
    {
        var web = Web();
        var video = new ServiceBalancer.Group("video", ServiceBalancer.Video, ["x", "y"]);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int webCalls = 0, videoCalls = 0;
        Task Monitor(ServiceBalancer.Group group)
        {
            group.Configure(ServiceCheckMode.Manual, false);
            return group.MonitorAsync(TimeSpan.Zero, () => true, token =>
                ServiceBalancer.CheckAsync(group, (_, _, _) =>
                {
                    if (group == web) webCalls++;
                    else videoCalls++;
                    finished.TrySetResult();
                    return Task.FromResult(group.FullScore);
                }, (_, _, _) => throw new InvalidOperationException(), _ => { }, token), _ => { }, stop.Token);
        }
        var both = Task.WhenAll(Monitor(web), Monitor(video));
        var progress = new ConnectionProgress("active") { Groups = [web, video], Phase = ConnectionProgress.Stage.Checking };
        var display = ConnectionProgress.Read(progress, "active", true, false);
        await Assert.That(display.Title).IsEqualTo(AppText.ChecksManual);
        await Assert.That(display.CanRetry).IsTrue();
        await Assert.That(web.Delay(true, TimeSpan.Zero)).IsEqualTo(Timeout.InfiniteTimeSpan);
        await Assert.That(web.RequestRetry(true)).IsTrue();
        await Assert.That(web.RequestRetry()).IsFalse();
        await finished.Task.WaitAsync(stop.Token);
        while (!web.CanCheck) await Task.Delay(1, stop.Token);
        await Assert.That(webCalls).IsEqualTo(1);
        await Assert.That(videoCalls).IsEqualTo(0);
        await Assert.That(web.LastScore).IsEqualTo(7);
        await Assert.That(web.CanRetry).IsFalse();
        await Assert.That(video.CanRetry).IsTrue();
        stop.Cancel();
        try { await both; } catch (OperationCanceledException) { }
        await Assert.That(web.RequestRetry(true)).IsFalse();
        await Assert.That(video.RequestRetry(true)).IsFalse();
    }

    [Test]
    public async Task FirstAcceptedRequestAfterResumeReachesTheNewRound()
    {
        var group = Web();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        int checks = 0;
        var monitor = group.MonitorAsync(TimeSpan.FromMinutes(1), () => true, _ =>
        {
            Interlocked.Increment(ref checks);
            group.Measured(group.FullScore);
            return Task.CompletedTask;
        }, _ => { }, limit.Token);
        async Task Idle()
        {
            while (!group.CanCheck) await Task.Delay(1, limit.Token);
        }
        try
        {
            for (int attempt = 1; attempt <= 20; attempt++)
            {
                group.Configure(ServiceCheckMode.Standard, true);
                while (group.LastScore != -1) await Task.Delay(1, limit.Token);
                group.Configure(ServiceCheckMode.Standard, false);
                await Idle();
                await Assert.That(group.RequestRetry(true)).IsTrue();
                await Idle();
                await Assert.That(Volatile.Read(ref checks)).IsEqualTo(attempt);
                await Assert.That(group.LastScore).IsEqualTo(group.FullScore);
            }
        }
        finally
        {
            limit.Cancel();
            try { await monitor; } catch (OperationCanceledException) { }
        }
    }

    [Test]
    [Arguments("sleep")]
    [Arguments("network")]
    [Arguments("lost")]
    [Arguments("disconnect")]
    [Arguments("manual")]
    public async Task PauseCancelsLiveWorkAndDoesNotTriggerAnotherCheck(string reason)
    {
        var group = Web();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var aborted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var monitor = group.MonitorAsync(TimeSpan.FromMinutes(1), () => true, async token =>
        {
            calls++;
            group.TestedNode("a");
            group.Measured(1);
            group.Recent.Remember("a", Environment.TickCount64);
            entered.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { aborted.TrySetResult(); }
        }, _ => { }, limit.Token);
        await Assert.That(group.RequestRetry(true)).IsTrue();
        await entered.Task.WaitAsync(limit.Token);
        if (reason is "disconnect" or "manual")
        {
            group.Configure(reason == "manual" ? ServiceCheckMode.Manual : ServiceCheckMode.Standard, reason == "disconnect");
            await aborted.Task.WaitAsync(limit.Token);
        }
        else
        {
            var network = new NetworkResumeManager();
            var transitions = new List<CheckEvent?>();
            network.CheckNetworkChanged += action =>
            {
                transitions.Add(action);
                group.Configure(ServiceCheckMode.Standard, network.IsRecovering);
            };
            await network.HandleChangeAsync(new Config { ResumeReconnect = false }, reason == "sleep", reason == "lost",
                _ => Task.CompletedTask, () => reason == "network" ? "card" : null, async token =>
                {
                    await aborted.Task.WaitAsync(token);
                    return true;
                }, limit.Token);
            await Assert.That(transitions.Count).IsEqualTo(2);
            await Assert.That(transitions[0]).IsEqualTo(reason == "sleep" ? CheckEvent.Sleep
                : reason == "lost" ? CheckEvent.RouteLost : CheckEvent.NetworkChanged);
            await Assert.That(transitions[1]).IsNull();
        }
        if (reason == "disconnect")
        {
            await Assert.That(group.RequestRetry(true)).IsFalse();
            group.Configure(ServiceCheckMode.Standard, false);
        }
        while (!group.CanCheck) await Task.Delay(1, limit.Token);
        await Assert.That(calls).IsEqualTo(1);
        if (reason != "manual")
        {
            await Assert.That(group.Tested).IsEqualTo(0);
            await Assert.That(group.LastSuccess).IsNull();
            await Assert.That(group.Recent.Read(Environment.TickCount64)).IsNull();
        }
        limit.Cancel();
        try { await monitor; } catch (OperationCanceledException) { }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task CancellingAnUnverifiedSwitchRestoresThePreviousRoute(bool duringCommand)
    {
        var group = Web();
        group.Pinned = "b";
        using var cancel = new CancellationTokenSource();
        var moves = new List<string?>();
        int requests = 0;
        Task<int> Measure(ServiceBalancer.Group _, string? tag, CancellationToken token)
        {
            if (cancel.IsCancellationRequested) throw new InvalidOperationException("request after cancellation");
            requests++;
            if (group.Pinned == "a") cancel.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(tag == null ? 1 : 7);
        }
        Task Select(ServiceBalancer.Group _, string? tag, CancellationToken token)
        {
            moves.Add(tag);
            if (duringCommand) cancel.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
        try
        {
            await ServiceBalancer.CheckAsync(group, Measure, Select, _ => { }, cancel.Token, CancellationToken.None);
            Assert.Fail("Cancelled check completed");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        await Assert.That(requests).IsEqualTo(duringCommand ? 4 : 5);
        await Assert.That(string.Join(",", moves)).IsEqualTo("a,b");
        await Assert.That(group.Pinned).IsEqualTo("b");
        await Assert.That(group.Session!.Snapshot().Single().Event).IsEqualTo(CheckEvent.Reverted);
        await Assert.That(group.Checking).IsFalse();
    }

    [Test]
    public async Task BoundedReportIncludesResultsButNoUserSuppliedText()
    {
        const string secret = "PRIVATE-CANARY";
        var session = new CheckSession();
        var group = new ServiceBalancer.Group(secret,
            [new("https://user:PRIVATE-CANARY@192.0.2.1/", 4, secret, secret), ServiceBalancer.Video[1]],
            [secret, "a"]) { Pinned = secret, Errors = [CheckFailure.Incomplete, CheckFailure.None] };
        for (int i = 0; i <= CheckSession.Limit; i++) session.Record(CheckEvent.Started);
        group.Measured(2);
        session.Received(7);
        session.Record(CheckEvent.Checked, group);
        session.Record(CheckEvent.Reverted, group);
        var progress = new ConnectionProgress(secret) { Groups = [group] };
        var report = CheckReport.Build(session, ServiceCheckMode.Manual, progress);
        group.ResetMeasurements(true);
        session.Record(CheckEvent.Disconnected);
        await Assert.That(report.Contains(secret)).IsFalse();
        await Assert.That(report.Contains("192.0.2.1")).IsFalse();
        await Assert.That(report.Contains("https://")).IsFalse();
        await Assert.That(report).Contains("7 B");
        await Assert.That(report).Contains(AppText.CheckReason(CheckFailure.Incomplete));
        await Assert.That(report).Contains(AppText.CheckAction(CheckEvent.Reverted));
        await Assert.That(report).Contains(string.Format(AppText.ChecksNodes, 1, 2));
        await Assert.That(report.Contains(AppText.CheckAction(CheckEvent.Disconnected))).IsFalse();
        await Assert.That(session.Snapshot().Length).IsEqualTo(CheckSession.Limit);
        await Assert.That(session.Snapshot()[0].Event).IsEqualTo(CheckEvent.Disconnected);
        await Assert.That(CheckReport.Build(session, ServiceCheckMode.Standard, new(secret) { EmptyBlockedPool = true }))
            .Contains(AppText.StepEmpty);
    }
}
