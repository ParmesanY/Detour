namespace ServiceLib.Tests.Manager;

public class GroupStallTests
{
    [Test]
    public async Task FasterRecoveryIsBoundedToCompleteLossAfterAStall()
    {
        var group = new ServiceBalancer.Group("pool", ServiceBalancer.Video, ["x","y"])
        {
            Early = true, Errors = [CheckFailure.Transport, CheckFailure.Timeout]
        };
        int mask = 0, live = 0;
        Task Check() => ServiceBalancer.CheckAsync(group, (_, node, _) =>
        {
            if (node == null) live++;
            return Task.FromResult(mask);
        },
            (_, _, _) => throw new InvalidOperationException(), _ => { }, default);
        foreach (var (delay, expected) in new[] { (10, 2), (30, 1), (60, 1), (90, 1), (120, 1), (120, 2) })
        {
            live = 0;
            await Check();
            await Assert.That(group.Delay(false)).IsEqualTo(TimeSpan.FromSeconds(delay));
            await Assert.That(live).IsEqualTo(expected);
            group.Early = false;
        }
        mask = 3;
        await Check();
        await Assert.That(group.Delay(false)).IsEqualTo(TimeSpan.FromMinutes(2));
        group.Early = true;
        mask = 1;
        await Check();
        await Assert.That(group.Delay(false)).IsEqualTo(TimeSpan.FromMinutes(2));
        mask = 0;
        group.Defer(1, CheckFailure.RateLimit, DateTimeOffset.UtcNow.AddMinutes(5));
        await Check();
        await Assert.That(group.Delay(false)).IsEqualTo(TimeSpan.FromMinutes(2));
        group.Configure(ServiceCheckMode.Manual, false);
        await Assert.That(group.Delay(false)).IsEqualTo(Timeout.InfiniteTimeSpan);
    }

    [Test]
    public async Task RecoveryStillRechecksTheLiveRouteBeforeMoving()
    {
        var group = new ServiceBalancer.Group("pool", ServiceBalancer.Video, ["x", "y"])
        {
            LastScore = 0, Episode = new(DateTimeOffset.UtcNow, 3, CheckFailure.Transport, true, Rounds: 1)
        };
        var order = new List<string>();
        await ServiceBalancer.CheckAsync(group, (_, node, _) =>
        {
            order.Add(node ?? "live");
            return Task.FromResult(order.Count == 1 ? 0 : 3);
        }, (_, _, _) => throw new InvalidOperationException(), _ => { }, default);
        await Assert.That(string.Join(",", order)).IsEqualTo("live,x,live");
        await Assert.That(group.LastScore).IsEqualTo(3);
    }

    private static StallWatchManager.Sample Sample(string id, string host = "v.googlevideo.com", string chain = Global.ProxyTag,
        string network = "tcp", string process = "browser.exe", string sniff = "") => StallWatchManager.ToSample(new()
        {
            id = id, chains = [chain], download = 16384, upload = 500,
            metadata = new() { host = host, sniffHost = sniff, network = network, destinationPort = "443", process = process }
        });

    [Test]
    public async Task RepeatedActivityOnTwoStalledConnectionsStartsOneEarlyCheckOnlyInThatGroup()
    {
        var detector = new StallWatchManager.Detector();
        var web = new ServiceBalancer.Group("web", ServiceBalancer.General, ["a", "b"]);
        var video = new ServiceBalancer.Group("media", ServiceBalancer.Video, ["c", "d"]);
        ServiceBalancer.Group[] groups = [web, video];
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var checkedVideo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var monitors = Task.WhenAll(groups.Select(group =>
        {
            group.Measured(group.FullScore);
            group.Configure(ServiceCheckMode.Economy, false);
            return group.MonitorAsync(TimeSpan.FromMinutes(4), () => true, _ =>
            {
                calls++;
                if (group == video && group.Early) checkedVideo.TrySetResult();
                group.Measured(group.FullScore);
                return Task.CompletedTask;
            }, _ => { }, stop.Token);
        }));
        var start = DateTime.Now;
        for (int tick = 0; tick <= 3; tick++)
        {
            var now = start.AddSeconds(tick * 5);
            var samples = new[] { Sample("first"), Sample("other"), Sample("web", "i.scdn.co") };
            var closed = detector.Observe(now, samples.Select(s => s with { Upload = s.Upload + tick * 50 }),
                s => StallWatchManager.SignalGroup(groups, s, now));
            await Assert.That(closed).IsEmpty();
            if (tick < 3) await Assert.That(calls).IsEqualTo(0);
        }
        await checkedVideo.Task.WaitAsync(stop.Token);
        while (!video.CanCheck) await Task.Delay(1, stop.Token);
        foreach (var id in new[] { "more", "again" })
            await Assert.That(StallWatchManager.SignalGroup(groups, Sample(id), start.AddSeconds(25))).IsFalse();
        stop.Cancel();
        try { await monitors; } catch (OperationCanceledException) { }
        await Assert.That(calls).IsEqualTo(1);
        await Assert.That(web.LastScore).IsEqualTo(7);
    }

    [Test]
    public async Task IgnoreLongWaitsOtherRoutesIdleSessionsAndUnknownServices()
    {
        var group = new ServiceBalancer.Group("pool", [.. ServiceBalancer.General, .. ServiceBalancer.Video], ["a", "b"]);
        group.Measured(31);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var pending = group.WaitForNextAsync(false, stop.Token);
        var now = DateTime.Now;
        var ignored = new[]
        {
            Sample("a", "chatgpt.com"), Sample("b", "api.openai.com"), Sample("c", "ytimg.com.example.org"),
            Sample("d", chain: Global.DirectTag), Sample("e", chain: "servers: custom"),
            Sample("f", network: "udp"), Sample("g", process: "TgWsProxy.exe"), Sample("h", "192.0.2.1"),
            Sample("i", "api.openai.com."), Sample("j", sniff: "i.scdn.co"), Sample("")
        };
        await Assert.That(Sample("both", sniff: "V.Googlevideo.com.").MainHttps).IsTrue();
        await Assert.That(Sample("conflict", sniff: "i.scdn.co").MainHttps).IsFalse();
        await Assert.That(StallWatchManager.IsLongWaitTarget("ChatGPT.com.", null)).IsTrue();
        foreach (var sample in ignored)
            await Assert.That(StallWatchManager.SignalGroup([group], sample, now)).IsFalse();
        var detector = new StallWatchManager.Detector();
        var signaled = new List<string>();
        for (int i = 0; i < 5; i++)
        {
            detector.Observe(now.AddSeconds(i * 5),
                [Sample("idle"), Sample("one") with { Upload = i == 0 ? 500 : 600 },
                    Sample("ok") with { Upload = 500 + i, Download = 16384 + i },
                    Sample("ai", "chatgpt.com") with { Upload = 500 + i }], s => signaled.Add(s.Id));
        }
        await Assert.That(signaled).IsEmpty();
        bool Signal(string id, int t) => StallWatchManager.SignalGroup([group], Sample(id), now.AddSeconds(t));
        await Assert.That(Signal("same", 0)).IsFalse();
        await Assert.That(Signal("same", 2)).IsFalse();
        await Assert.That(Signal("fresh", 11)).IsFalse();
        await Assert.That(Signal("next", 16)).IsTrue();
        await pending;
    }

    [Test]
    public async Task NoAutomaticWakeForManualOrPausedGroups()
    {
        var group = new ServiceBalancer.Group("pool", ServiceBalancer.Video, ["a", "b"]);
        group.Measured(3);
        group.Configure(ServiceCheckMode.Manual, false);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var pending = group.WaitForNextAsync(false, stop.Token);
        var now = DateTime.Now;
        await Assert.That(group.SignalStall("a", now)).IsFalse();
        await Assert.That(group.SignalStall("b", now)).IsFalse();
        group.Configure(ServiceCheckMode.Standard, true);
        await Assert.That(group.SignalStall("c", now)).IsFalse();
        await Assert.That(group.SignalStall("d", now)).IsFalse();
        await Assert.That(pending.IsCompleted).IsFalse();
        stop.Cancel();
        try { await pending; } catch (OperationCanceledException) { }
    }
}
