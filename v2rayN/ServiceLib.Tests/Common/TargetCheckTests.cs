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
