namespace ServiceLib.Tests.Common;

public class TargetCheckTests
{
    private static ServiceBalancer.Group Pool() => new("pool", [.. ServiceBalancer.General, .. ServiceBalancer.Video],
        ["a", "b", "c", "d"], true) { Session = new() };

    private sealed class Replies(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(respond(request));
    }

    private sealed class Gate(Func<Uri, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => send(request.RequestUri!, token);
    }

    [Test]
    public async Task ConnectLeavesCoalescedHttp2SettingsForTheRoutingClient()
    {
        byte[] settings = [0, 0, 0, 4, 0, 0, 0, 0, 0];
        using var stream = new MemoryStream([.. "HTTP/1.1 200 Connection established\r\n\r\n"u8, .. settings]);
        await BalanceChannel.ReadConnectResponseAsync(stream, default);
        var frame = new byte[settings.Length];
        await stream.ReadExactlyAsync(frame);
        await Assert.That(frame.SequenceEqual(settings)).IsTrue();
    }

    [Test]
    [Arguments("HTTP/1.1 407 Proxy Authentication Required\r\n\r\n")]
    [Arguments("HTTP/1.1 200 OK\r\n")]
    public async Task ConnectRequiresACompleteSuccessfulResponse(string response)
    {
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes(response));
        await Assert.That(async () => await BalanceChannel.ReadConnectResponseAsync(stream, default)).Throws<IOException>();
    }

    [Test]
    public async Task FirstSuccessfulLiveTargetMarksRouteWhileASlowerRequestIsStillRunning()
    {
        var group = Pool();
        var timing = new ConnectionProgress.Timing();
        group.Timing = timing;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var delayed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new HttpClient(new Gate(async (uri, token) =>
        {
            var target = group.Targets.Single(t => new Uri(t.Url) == uri);
            if (target == group.Targets[4] && !delayed.Task.IsCompleted) await delayed.Task.WaitAsync(token);
            return Payload(target);
        }));
        var check = BalanceChannel.MeasureTargetsAsync(client, group, false, limit.Token);
        await Assert.That(check.IsCompleted).IsFalse();
        await Assert.That(timing.RouteMs >= 0).IsTrue();
        await Assert.That(timing.AppMs).IsEqualTo(-1L);
        delayed.SetResult();
        await Assert.That(await check).IsEqualTo(31);
        group.Timing = new();
        await BalanceChannel.MeasureTargetsAsync(client, group, true, limit.Token);
        await Assert.That(group.Timing.RouteMs).IsEqualTo(-1L);
    }

    [Test]
    public async Task VerifiedSocksStartsChecksEarlierButOneSlowStartNeverSelectsAnotherNode()
    {
        var group = Pool();
        var timing = new ConnectionProgress.Timing();
        group.Timing = timing;
        timing.Port();
        using var stop = new CancellationTokenSource();
        var before = Environment.TickCount64;
        var wait = group.WaitForNextAsync(false, stop.Token, TimeSpan.FromSeconds(5));
        await Assert.That(group.NextCheck < DateTimeOffset.UtcNow.AddSeconds(4)).IsTrue();
        await Assert.That(group.WarmupUntil >= before + 5000).IsTrue();
        stop.Cancel();
        try { await wait; Assert.Fail("cancelled"); }
        catch (OperationCanceledException) { }
        var warmup = group.WarmupUntil = Environment.TickCount64 + 80;
        int calls = 0;
        long second = 0;
        await ServiceBalancer.CheckAsync(group, (_, node, _) =>
        {
            if (node != null) throw new InvalidOperationException("Unexpected reserve");
            if (++calls == 1) return Task.FromResult(0);
            second = Environment.TickCount64;
            return Task.FromResult(31);
        }, (_, _, _) => throw new InvalidOperationException("Unexpected switch"), _ => { }, default);
        await Assert.That(calls).IsEqualTo(2);
        await Assert.That(second >= warmup - 10).IsTrue();
        await Assert.That(group.LastScore).IsEqualTo(31);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task OutageStartsLastRequestOnFirstPositiveAndDoesNotCountCancellation(bool cancel)
    {
        var group = Pool();
        group.AllDown = true;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var last = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int started = 0;
        using var client = new HttpClient(new Gate(async (uri, token) =>
        {
            Interlocked.Increment(ref started);
            int i = Array.FindIndex(group.Targets, t => new Uri(t.Url) == uri);
            if (i == 0) await first.Task.WaitAsync(token);
            else if (i == 4) last.TrySetResult();
            else
            {
                await last.Task.WaitAsync(token);
                return new HttpResponseMessage(HttpStatusCode.BadGateway);
            }
            return Payload(group.Targets[i]);
        }));
        var result = BalanceChannel.MeasureTargetsAsync(client, group, true, stop.Token);
        await Assert.That(started).IsEqualTo(4);
        if (cancel)
        {
            stop.Cancel();
            try { await result; Assert.Fail("cancelled"); }
            catch (OperationCanceledException) { }
            await Assert.That(started).IsEqualTo(4);
        }
        else
        {
            first.SetResult();
            await Assert.That(await result).IsEqualTo(17);
            await Assert.That(started).IsEqualTo(5);
        }
        await Assert.That(group.Session!.Skipped).IsEqualTo(0);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ManualAndDeferredChecksNeverDropAnExtraTarget(bool manual)
    {
        var group = Pool();
        if (manual) group.Configure(ServiceCheckMode.Manual, false);
        else group.Defer(0, CheckFailure.RateLimit, DateTimeOffset.UtcNow.AddMinutes(2));
        int calls = 0;
        using var client = new HttpClient(new Replies(_ =>
        {
            calls++;
            return new(HttpStatusCode.BadGateway);
        }));
        await ServiceBalancer.CheckAsync(group,
            (g, node, token) => BalanceChannel.MeasureTargetsAsync(client, g, node != null, token),
            (_, _, _) => throw new InvalidOperationException(), _ => { }, default);
        await Assert.That(calls).IsEqualTo(manual ? 25 : 20);
        await Assert.That(group.Session!.Skipped).IsEqualTo(0);
    }

    private static HttpResponseMessage Payload(ServiceBalancer.Target target, bool partial = false)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[partial ? target.Bytes / 2 : target.Bytes])
        };
        response.Content.Headers.ContentType = new(target.MediaType.EndsWith('/') ? "image/jpeg" : target.MediaType);
        return response;
    }

    [Test]
    [Arguments(429, "", "RateLimit", 300)]
    [Arguments(429, "9999999", "RateLimit", 3600)]
    [Arguments(429, "invalid", "RateLimit", 300)]
    [Arguments(503, "0", "RetryLater", 5)]
    [Arguments(503, "20", "RetryLater", 20)]
    [Arguments(503, "date", "RetryLater", 100)]
    [Arguments(503, "invalid", "Http", 0)]
    [Arguments(403, "", "Http", 0)]
    [Arguments(403, "challenge", "Challenge", 300)]
    [Arguments(200, "challenge", "Challenge", 300)]
    public async Task OnlyAnExplicitPauseCanDeferATarget(int status, string header, string reason, int seconds)
    {
        var group = Pool();
        using var client = new HttpClient(new Replies(_ =>
        {
            var message = Payload(group.Targets[0]);
            message.StatusCode = (HttpStatusCode)status;
            if (header == "challenge") message.Headers.Add("cf-mitigated", "challenge");
            else if (header == "date") message.Headers.RetryAfter = new(DateTimeOffset.UtcNow.AddSeconds(seconds));
            else if (header.Length > 0) message.Headers.TryAddWithoutValidation("Retry-After", header);
            return message;
        }));
        var start = DateTimeOffset.UtcNow;
        var response = await BalanceChannel.ReadAsync(client, group.Targets[0], default, group.Session,
            (failure, until) => group.Defer(0, failure, until));
        await Assert.That(response.Failure.ToString()).IsEqualTo(reason);
        await Assert.That(group.Session!.Bytes).IsEqualTo(0L);
        var wait = group.Deferred(0, start);
        if (seconds == 0) await Assert.That(wait).IsNull();
        else
        {
            await Assert.That(wait!.Until >= start.AddSeconds(seconds - 1)).IsTrue();
            await Assert.That(wait.Until <= DateTimeOffset.UtcNow.AddSeconds(seconds)).IsTrue();
            await Assert.That(group.Deferred(0, wait.Until)).IsNull();
        }
    }

    [Test]
    public async Task OneDeferredTargetCannotTriggerSelectionOrBlockOtherRepairs()
    {
        var group = Pool();
        int limited = 0, reserves = 0;
        bool broken = false, candidate = false;
        using var client = new HttpClient(new Replies(request =>
        {
            var index = Array.FindIndex(group.Targets, t => new Uri(t.Url) == request.RequestUri);
            if (index == 0)
            {
                limited++;
                return new(HttpStatusCode.TooManyRequests);
            }
            return Payload(group.Targets[index], broken && !candidate && group.Pinned == null && index == 2);
        }));
        Task Check() => ServiceBalancer.CheckAsync(group, (g, node, token) =>
        {
            candidate = node != null;
            if (candidate) reserves++;
            return BalanceChannel.MeasureTargetsAsync(client, g, candidate, token);
        }, (_, _, _) => Task.CompletedTask, _ => { }, default);
        await Check();
        await Check();
        await Assert.That(reserves).IsEqualTo(0);
        await Assert.That(group.LastScore).IsEqualTo(30);
        broken = true;
        await Check();
        await Assert.That(limited).IsEqualTo(1);
        await Assert.That(reserves).IsEqualTo(1);
        await Assert.That(group.Pinned).IsEqualTo("a");
        await Assert.That(group.LastScore).IsEqualTo(30);
        await Assert.That(group.Errors[0]).IsEqualTo(CheckFailure.RateLimit);
        await Assert.That(CheckReport.Problems(group)).Contains(AppText.CheckReason(CheckFailure.RateLimit));
    }

    [Test]
    public async Task ReserveRateLimitStopsTheSearchForThatTargetAndDoesNotTriggerASwitch()
    {
        var group = Pool();
        int requests = 0;
        using var client = new HttpClient(new Replies(request =>
        {
            requests++;
            var target = group.Targets.Single(t => new Uri(t.Url) == request.RequestUri);
            return requests == 11 ? new(HttpStatusCode.TooManyRequests) : Payload(target, target == group.Targets[4]);
        }));
        Task Check() => ServiceBalancer.CheckAsync(group,
            (g, node, token) => BalanceChannel.MeasureTargetsAsync(client, g, node != null, token),
            (_, _, _) => throw new InvalidOperationException(), _ => { }, default);
        await Check();
        await Assert.That(group.DeferredMask).IsEqualTo(16);
        await Assert.That(requests).IsEqualTo(11);
        await Check();
        await Assert.That(requests).IsEqualTo(15);
        await Assert.That(group.LastScore).IsEqualTo(15);
    }

    [Test]
    public async Task OutageSkipsOnlyAnIneligibleReserveNeverTheLiveRoute()
    {
        var group = Pool();
        int requests = 0, last = 0;
        using var client = new HttpClient(new Replies(request =>
        {
            requests++;
            if (request.RequestUri == new Uri(group.Targets[4].Url)) last++;
            return new(HttpStatusCode.BadGateway);
        }));
        await ServiceBalancer.CheckAsync(group,
            (g, node, token) => BalanceChannel.MeasureTargetsAsync(client, g, node != null, token),
            (_, _, _) => throw new InvalidOperationException(), _ => { }, default);
        await Assert.That(requests).IsEqualTo(2 * 5 + 3 * 4);
        await Assert.That(last).IsEqualTo(2);
        await Assert.That(group.Session!.Skipped).IsEqualTo(3);
        await Assert.That(group.Errors.Length).IsEqualTo(5);
        await Assert.That(group.AllDown).IsFalse();
    }

    [Test]
    public async Task LastReplyCanMakeAReserveEligible()
    {
        var group = Pool();
        group.AllDown = true;
        for (int mask = 0; mask <= group.FullScore; mask++)
        {
            int calls = 0;
            using var client = new HttpClient(new Replies(request =>
            {
                var i = Array.FindIndex(group.Targets, t => new Uri(t.Url) == request.RequestUri);
                calls++;
                return (mask & 1 << i) != 0 ? Payload(group.Targets[i]) : new(HttpStatusCode.BadGateway);
            }));
            var actual = await BalanceChannel.MeasureTargetsAsync(client, group, true, default);
            await Assert.That(actual).IsEqualTo(mask == 16 ? 0 : mask);
            await Assert.That(calls).IsEqualTo((mask & 15) == 0 ? 4 : 5);
        }
    }

    [Test]
    public async Task SevenPartialCyclesReadOnlyTheMissingObjectOnUnsuccessfulReserves()
    {
        var group = Pool();
        int requests = 0, incomplete = 0;
        using var client = new HttpClient(new Replies(request =>
        {
            requests++;
            var target = group.Targets.Single(t => new Uri(t.Url) == request.RequestUri);
            if (target == group.Targets[4]) incomplete++;
            return Payload(target, target == group.Targets[4]);
        }));
        for (int i = 0; i < 7; i++)
        {
            await ServiceBalancer.CheckAsync(group,
                (g, node, token) => BalanceChannel.MeasureTargetsAsync(client, g, node != null, token),
                (_, _, _) => throw new InvalidOperationException(), _ => { }, default);
            await Assert.That(group.LastScore).IsEqualTo(15);
            await Assert.That(group.Errors[4]).IsEqualTo(CheckFailure.Incomplete);
        }
        await Assert.That(group.Session!.Bytes).IsEqualTo(2020L * 1024);
        await Assert.That(requests).IsEqualTo(85);
        await Assert.That(incomplete).IsEqualTo(29);
    }

    [Test]
    [Arguments(0)]
    [Arguments(2)]
    [Arguments(4)]
    public async Task SuccessfulReserveChecksEveryOtherTargetBeforeSwitching(int missing)
    {
        var group = Pool();
        var requests = new List<int>();
        string? candidate = null;
        using var client = new HttpClient(new Replies(request =>
        {
            var i = Array.FindIndex(group.Targets, t => new Uri(t.Url) == request.RequestUri);
            if (candidate != null) requests.Add(i);
            return Payload(group.Targets[i], (candidate ?? group.Pinned) == null && i == missing);
        }));
        await ServiceBalancer.CheckAsync(group, (g, node, token) =>
        {
            candidate = node;
            return BalanceChannel.MeasureTargetsAsync(client, g, node != null, token);
        }, (_, _, _) => Task.CompletedTask, _ => { }, default);
        await Assert.That(requests[0]).IsEqualTo(missing);
        await Assert.That(requests.Count).IsEqualTo(5);
        await Assert.That(requests.Distinct().Count()).IsEqualTo(5);
        await Assert.That(group.LastScore).IsEqualTo(31);
        await Assert.That(group.Pinned).IsEqualTo("a");
    }

    [Test]
    public async Task DoNotCombineAlternatingFailuresIntoASuccess()
    {
        var group = Pool();
        var scores = new Queue<int>([15, 23]);
        await ServiceBalancer.CheckAsync(group, (_, _, _) => Task.FromResult(scores.Dequeue()),
            (_, _, _) => throw new InvalidOperationException(), _ => { }, default);
        await Assert.That(group.LastScore).IsEqualTo(23);
        await Assert.That(group.Recent.Read(Environment.TickCount64)).IsNull();
    }
}
