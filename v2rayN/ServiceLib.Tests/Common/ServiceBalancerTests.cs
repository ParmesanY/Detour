namespace ServiceLib.Tests.Common;

public class ServiceBalancerTests
{
    private static ServiceBalancer.Group General() => new("web", ServiceBalancer.General, ["a", "b", "c", "d"]);

    [Test]
    [Arguments("//unit.invalid:443 [detour-check-fixture -> node-a]", true)]
    [Arguments("tcp:unit.invalid:443 [detour-check-fixture >> node-a]", true)]
    [Arguments("//unit.invalid:443 [detour-check-fixture-other -> node-a]", false)]
    [Arguments("//unit.invalid:443 [unrelated -> detour-check-fixture]", false)]
    [Arguments("//unit.invalid:80 [detour-check-fixture -> node-a]", false)]
    [Arguments("//unit.invalid:443 [detour-check-fixture ->", false)]
    public async Task IdentifyOnlyThePrivateProbeInbound(string record, bool valid)
    {
        var route = BalanceChannel.ReadExit($"from 127.0.0.1:54682 accepted {record}", "detour-check-fixture");
        await Assert.That(route.HasValue).IsEqualTo(valid);
        if (valid)
        {
            await Assert.That(route?.Host).IsEqualTo("unit.invalid");
            await Assert.That(route?.Tag).IsEqualTo("node-a");
        }
    }

    private const string Shared = """
        {
          "inbounds":[],
          "outbounds":[
            {"tag":"n-a","protocol":"vless"},{"tag":"n-b","protocol":"hysteria"},
            {"tag":"n-direct","protocol":"freedom"},{"tag":"elsewhere","protocol":"vless"}
          ],
          "routing":{
            "balancers":[{"tag":"web","selector":["n-"],"strategy":{"type":"leastLoad"},"fallbackTag":"n-direct"}],
            "rules":[{"type":"field","network":"tcp,udp","balancerTag":"web"}]
          },
          "burstObservatory":{"subjectSelector":["n-"],"pingConfig":{
            "timeout":"3s","interval":"1m","sampling":1,"destination":"http://www.gstatic.com/generate_204","connectivity":""}}
        }
        """;

    [Test]
    [Arguments(true, 2)]
    [Arguments(false, 5)]
    public async Task EarlierFirstCheckOnlyForBlockedSinglePool(bool protect, int seconds)
    {
        var root = JsonNode.Parse(Shared.Replace("n-direct", "direct"))!.AsObject();
        if (protect) CustomConfigObservatory.Adjust(root);
        var plan = ServiceBalancer.Attach(root)!;
        await Assert.That(plan.InitialDelay).IsEqualTo(TimeSpan.FromSeconds(seconds));
        await Assert.That(plan.Groups.Single().Pinned).IsNull();
    }

    [Test]
    public async Task MixedPoolIncludesVideoAndKeepsProviderPolicy()
    {
        var root = JsonNode.Parse(Shared)!.AsObject();
        var before = root.DeepClone();
        await Assert.That(CustomConfigObservatory.Adjust(root)).IsFalse();
        var group = ServiceBalancer.Attach(root)!.Groups.Single();
        await Assert.That(group.Targets.SequenceEqual(ServiceBalancer.General.Concat(ServiceBalancer.Video))).IsTrue();
        await Assert.That(string.Join(",", group.Candidates.Order())).IsEqualTo("n-a,n-b");
        await Assert.That(JsonNode.DeepEquals(before["burstObservatory"], root["burstObservatory"])).IsTrue();
        await Assert.That(JsonNode.DeepEquals(before["routing"]!["balancers"], root["routing"]!["balancers"])).IsTrue();
        await Assert.That(JsonNode.DeepEquals(before["outbounds"], root["outbounds"])).IsTrue();
        // A faster web-only candidate must not displace a working video route.
        await ServiceBalancer.CheckAsync(group, (_, tag, _) => Task.FromResult(tag == null ? 24 : 7),
            (_, _, _) => throw new InvalidOperationException(), _ => { }, default);
        await Assert.That(group.Pinned).IsNull();
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    public async Task DirectFallbackBlockedBeforeMonitorStarts(int count)
    {
        var profile = JsonNode.Parse(Shared.Replace("n-direct", "direct"))!.AsObject();
        var exits = profile["outbounds"]!.AsArray();
        exits.RemoveAt(3);
        while (exits.Count > count + 1) exits.RemoveAt(0);
        exits.Add(new JsonObject { ["tag"] = "direct-detour-deny", ["protocol"] = "freedom" });
        profile["routing"]!["rules"]!.AsArray().Insert(0, new JsonObject
        {
            ["type"] = "field", ["domain"] = new JsonArray("domain:local.example"), ["outboundTag"] = "direct"
        });
        var input = profile.ToJsonString();
        var output = CustomConfigFragment.ApplyPolicy(input, null, null);
        var generated = JsonNode.Parse(output)!;
        var fallback = generated["routing"]!["balancers"]![0]!["fallbackTag"]!.ToString();
        await Assert.That(fallback == "direct-detour-deny").IsFalse();
        await Assert.That(generated["outbounds"]!.AsArray().Single(o => o!["tag"]!.ToString() == fallback)!["protocol"]!.ToString()).IsEqualTo("blackhole");
        await Assert.That(JsonNode.DeepEquals(generated["routing"]!["rules"], profile["routing"]!["rules"])).IsTrue();
        await Assert.That(JsonNode.DeepEquals(generated["burstObservatory"], profile["burstObservatory"])).IsTrue();
        await Assert.That(ReferenceEquals(output, CustomConfigFragment.ApplyPolicy(output, null, null))).IsTrue();
        var test = JsonNode.Parse(CustomConfigFragment.BuildTestConfig(input, 23456, null)!)!;
        await Assert.That(JsonNode.DeepEquals(test["routing"], generated["routing"])).IsTrue();
        await Assert.That(JsonNode.DeepEquals(test["outbounds"], generated["outbounds"])).IsTrue();
        _ = ServiceBalancer.Attach(generated.AsObject(), out var empty);
        await Assert.That(empty).IsEqualTo(count == 0);
    }

    [Test]
    [Arguments("freedom", "blackhole")]
    [Arguments("freedom", "vless")]
    [Arguments("\"freedom\"", "\"freedom\",\"proxySettings\":{\"tag\":\"n-a\"}")]
    [Arguments("\"freedom\"", "\"freedom\",\"settings\":{\"redirect\":\"127.0.0.1:8080\"}")]
    [Arguments("\"freedom\"", "\"freedom\",\"streamSettings\":{\"sockopt\":{\"dialerProxy\":\"n-b\"}}")]
    [Arguments("leastLoad", "leastPing")]
    [Arguments("tcp,udp", "udp")]
    [Arguments("gstatic.com", "example.test")]
    [Arguments("hysteria", "socks")]
    [Arguments("\"n-\"", "\"\"")]
    [Arguments("\"fallbackTag\":\"direct\"", "\"fallbackTag\":\"unknown\"")]
    public async Task PreserveOtherFallbackPolicies(string from, string to)
    {
        var json = Shared.Replace("n-direct", "direct").Replace(from, to);
        await Assert.That(ReferenceEquals(json, CustomConfigFragment.ApplyPolicy(json, null, null))).IsTrue();
    }

    [Test]
    [Arguments("n-b", "excluded")]
    [Arguments("vless", "blackhole")]
    [Arguments("leastLoad", "leastPing")]
    [Arguments("http://", "https://")]
    [Arguments("1m", "2m")]
    [Arguments("gstatic.com", "example.test")]
    [Arguments("\"sampling\":1", "\"sampling\":2")]
    [Arguments("\"inbounds\":[]", "\"inbounds\":[],\"api\":{}")]
    [Arguments("\"network\":\"tcp,udp\"", "\"network\":\"udp\"")]
    public async Task UnknownOrUndersizedPoolsStayUntouched(string from, string to)
    {
        var root = JsonNode.Parse(Shared.Replace(from, to))!.AsObject();
        var before = root.DeepClone();
        await Assert.That(ServiceBalancer.Attach(root)).IsNull();
        await Assert.That(JsonNode.DeepEquals(before, root)).IsTrue();
    }

    [Test]
    public async Task LeaveOverlappingVideoGroupsToXray()
    {
        var root = JsonNode.Parse(Shared.Replace("hysteria", "vless").Replace("3s", "6s")
            .Replace("http://", "https://"))!.AsObject();
        var pools = root["routing"]!["balancers"]!.AsArray();
        var rules = root["routing"]!["rules"]!.AsArray();
        pools.Add(pools[0]!.DeepClone());
        pools[1]!["tag"] = "video";
        rules[0]!["domain"] = new JsonArray("domain:youtube.com");
        rules.Add(rules[0]!.DeepClone());
        rules[1]!["balancerTag"] = "video";
        var before = root.DeepClone();
        await Assert.That(ServiceBalancer.Attach(root)).IsNull();
        await Assert.That(JsonNode.DeepEquals(before, root)).IsTrue();
    }

    [Test]
    [Arguments(200, 24576, "text/html", 1)]
    [Arguments(200, 65536, "text/html", 1)]
    [Arguments(200, 24575, "text/html", 0)]
    [Arguments(200, 0, "text/html", 0)]
    [Arguments(200, 24576, "image/png", 0)]
    [Arguments(200, 24576, "text/html-extra", 0)]
    [Arguments(503, 24576, "text/html", 0)]
    [Arguments(302, 24576, "text/html", 0)]
    public async Task RequiresPayload(int status, int length, string mediaType, int expected)
    {
        using var client = new HttpClient(new Reply(status, length, mediaType));
        var partial = false;
        var score = await BalanceChannel.CheckAsync(client, ServiceBalancer.General[0], 1, default, () => partial = true);
        await Assert.That(score).IsEqualTo(expected);
        await Assert.That(partial).IsEqualTo(status == 200 && mediaType == "text/html" && length < 24576);
        var session = new CheckSession();
        var result = await BalanceChannel.ReadAsync(client, ServiceBalancer.General[0], default, session);
        var failure = status != 200 ? CheckFailure.Http : mediaType != "text/html" ? CheckFailure.Content
            : length < 24576 ? CheckFailure.Incomplete : CheckFailure.None;
        await Assert.That(result.Failure).IsEqualTo(failure);
        await Assert.That(session.Bytes).IsEqualTo(status == 200 && mediaType == "text/html" ? Math.Min(length, 24576L) : 0L);
    }

    private sealed class Reply(int status, int length, string type) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new ByteArrayContent(new byte[length]) };
            response.Content.Headers.ContentType = new(type);
            return Task.FromResult(response);
        }
    }

    [Test]
    [Arguments(7, 0, 0, 1)]
    [Arguments(3, 7, 0, 2)]
    [Arguments(3, 3, 6, 5)]
    [Arguments(0, 0, 1, 5)]
    [Arguments(0, 0, 0, 5)]
    public async Task NoSwitchWithoutConfirmedGain(int first, int repeat, int other, int calls)
    {
        var group = General();
        int reads = 0;
        await ServiceBalancer.CheckAsync(group, (_, tag, _) =>
        {
            reads++;
            return Task.FromResult(tag == null ? reads == 1 ? first : repeat : other);
        }, (_, _, _) => throw new InvalidOperationException(), _ => { }, default);
        await Assert.That(reads).IsEqualTo(calls);
        await Assert.That(group.Pinned).IsNull();
    }

    [Test]
    public async Task RestoresAllServicesAndLeavesOtherGroupsAlone()
    {
        var group = General();
        var video = new ServiceBalancer.Group("video", ServiceBalancer.Video, ["x", "y"]);
        var moves = new List<string?>();
        await ServiceBalancer.CheckAsync(group, (g, tag, _) => Task.FromResult((tag ?? g.Pinned) switch
        {
            null => 1, "a" => 3, "b" => 6, _ => 7
        }), (_, tag, _) => { moves.Add(tag); return Task.CompletedTask; }, _ => { }, default);
        await Assert.That(moves.Single()).IsEqualTo("c");
        await Assert.That(group.Pinned).IsEqualTo("c");
        await Assert.That(video.Pinned).IsNull();
    }

    [Test]
    public async Task PreferMoreWorkingChecksWhenNeitherCandidateCoversTheOther()
    {
        var group = new ServiceBalancer.Group("pool", [.. ServiceBalancer.General, .. ServiceBalancer.Video], ["a", "b", "c"]);
        await ServiceBalancer.CheckAsync(group, (g, tag, _) => Task.FromResult((tag ?? g.Pinned) switch
        {
            null => 1, "a" => 3, "b" => 29, _ => 30
        }), (_, _, _) => Task.CompletedTask, _ => { }, default);
        await Assert.That(group.Pinned).IsEqualTo("b");
        await Assert.That(group.LastScore).IsEqualTo(29);
        await Assert.That(group.Recent.Read(Environment.TickCount64)).IsNull();
    }

    [Test]
    public async Task SequentialSearchKeepsARecoveredNativeRoute()
    {
        var group = General();
        int checks = 0;
        await ServiceBalancer.CheckAsync(group, (_, tag, _) =>
            Task.FromResult(tag == null && ++checks < 3 ? 1 : 7),
            (_, _, _) => throw new InvalidOperationException(), _ => { }, default);
        await Assert.That(group.LastScore).IsEqualTo(7);
        await Assert.That(group.Pinned).IsNull();
    }

    [Test]
    [Arguments(null, 0)]
    [Arguments(null, 1)]
    [Arguments("d", 6)]
    public async Task RestoreRouteWhenSuccessfulRpcDoesNotImproveCoverage(string? previous, int confirmed)
    {
        var group = General();
        group.Pinned = previous;
        var moves = new List<string?>();
        await ServiceBalancer.CheckAsync(group, (g, tag, _) =>
            Task.FromResult(tag != null ? 7 : g.Pinned == previous ? 1 : confirmed),
            (_, next, _) => { moves.Add(next); return Task.CompletedTask; }, _ => { }, default);
        await Assert.That(moves.Count).IsEqualTo(2);
        await Assert.That(moves[0]).IsEqualTo("a");
        await Assert.That(moves[1]).IsEqualTo(previous);
        await Assert.That(group.Pinned).IsEqualTo(previous);
        await Assert.That(group.LastScore).IsEqualTo(1);
        await Assert.That(group.Recent.Read(Environment.TickCount64)).IsNull();
    }

    [Test]
    public async Task DoNotKeepADeadPreviousPinOrSwitchBasedOnOneActualReply()
    {
        var group = General();
        group.Pinned = "d";
        await ServiceBalancer.CheckAsync(group, (g, tag, _) =>
            Task.FromResult(tag != null ? 7 : g.Pinned == "a" ? 1 : 0),
            (_, _, _) => Task.CompletedTask, _ => { }, default);
        await Assert.That(group.Pinned).IsNull();
        await Assert.That(group.LastScore).IsEqualTo(0);
    }

    [Test]
    public async Task RestoreWorkingPinIfConfirmationThrows()
    {
        var group = General();
        group.Pinned = "d";
        var moves = new List<string?>();
        try
        {
            await ServiceBalancer.CheckAsync(group, (g, tag, _) =>
                Task.FromResult(tag != null ? 7 : g.Pinned == "d" ? 1 : throw new IOException()),
                (_, next, _) => { moves.Add(next); return Task.CompletedTask; }, _ => { }, default);
            Assert.Fail("Expected a failed measurement");
        }
        catch (IOException) { }
        await Assert.That(moves.SequenceEqual(["a", "d"])).IsTrue();
        await Assert.That(group.Pinned).IsEqualTo("d");
        await Assert.That(group.LastScore).IsEqualTo(1);
        await Assert.That(group.Selecting).IsFalse();
    }

    [Test]
    public async Task SaveOnlyWhatTheGroupActuallyDelivered()
    {
        var group = General();
        await ServiceBalancer.CheckAsync(group, (g, tag, _) =>
            Task.FromResult(tag != null ? 7 : g.Pinned == null ? 0 : 3),
            (_, _, _) => Task.CompletedTask, _ => { }, default);
        await Assert.That(group.LastScore).IsEqualTo(3);
        await Assert.That(group.Recent.Read(Environment.TickCount64)).IsNull();
    }

    [Test]
    public async Task FailedGroupCanBeRetriedOnceWithoutWakingHealthyGroup()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var web = General();
        var video = new ServiceBalancer.Group("other", ServiceBalancer.Video, ["x","y"]) { LastScore = 3 };
        web.LastScore = 1;
        var waiting = web.WaitForNextAsync(false, stop.Token);
        var healthy = video.WaitForNextAsync(false, stop.Token);
        await Assert.That(web.CanRetry).IsTrue();
        await Assert.That(video.RequestRetry()).IsFalse();
        await Assert.That(web.RequestRetry()).IsTrue();
        await Assert.That(web.RequestRetry()).IsFalse();
        await waiting;
        await Assert.That(web.LastScore).IsEqualTo(-1);
        await Assert.That(healthy.IsCompleted).IsFalse();
        var old = web.WaitForNextAsync(false, stop.Token);
        stop.Cancel();
        try { await Task.WhenAll(old, healthy); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        await Assert.That(web.RequestRetry()).IsFalse();
        await Assert.That(video.LastScore).IsEqualTo(3);
    }

    [Test]
    public async Task ReleaseFailedOverrideAndRotateCandidates()
    {
        var group = General();
        group.Pinned = "b";
        var tested = new List<string>();
        var moves = new List<string?>();
        await ServiceBalancer.CheckAsync(group, (_, tag, _) =>
        {
            if (tag != null) tested.Add(tag);
            return Task.FromResult(0);
        }, (_, tag, _) => { moves.Add(tag); return Task.CompletedTask; }, _ => { }, default);
        await Assert.That(string.Join(",", tested)).IsEqualTo("a,c,d");
        await Assert.That(moves.Single()).IsNull();
        await Assert.That(group.Pinned).IsNull();
    }

    [Test]
    public async Task OutageUsesSecondWorkingMemberWithoutWaitingForStalledFirst()
    {
        var group = new ServiceBalancer.Group("web", ServiceBalancer.General, ["slow", "ok", "unused"], true);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        bool stopped = false;
        await ServiceBalancer.CheckAsync(group, async (_, tag, token) =>
        {
            if (tag == null) return group.Pinned == "ok" ? 7 : 0;
            if (tag == "ok") return 7;
            if (tag != "slow") throw new InvalidOperationException();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { stopped = true; }
            return 0;
        }, (_, _, _) => Task.CompletedTask, _ => { }, limit.Token);
        await Assert.That(stopped).IsTrue();
        await Assert.That(group.Pinned).IsEqualTo("ok");
        await Assert.That(group.Cursor).IsEqualTo(2);
    }

    [Test]
    public async Task CountFreshCoverageAndSkipUnneededThirdCandidate()
    {
        var group = new ServiceBalancer.Group("web", ServiceBalancer.General, ["failed", "ok", "unused"], true);
        int checks = 0;
        string? message = null;
        await ServiceBalancer.CheckAsync(group, (g, tag, _) => Task.FromResult((tag ?? g.Pinned) switch
        {
            null => ++checks == 3 ? 1 : 0,
            "failed" => 0,
            "ok" => 7,
            _ => throw new InvalidOperationException()
        }), (_, _, _) => Task.CompletedTask, line => message = line, default);
        await Assert.That(group.Pinned).IsEqualTo("ok");
        await Assert.That(group.Cursor).IsEqualTo(2);
        await Assert.That(message).Contains("1 -> 3/3");
    }

    [Test]
    [Arguments(7, 7)]
    [Arguments(3, 4)]
    [Arguments(3, 3)]
    public async Task LateCandidateCannotReplaceRecoveredOrComplementaryServices(int score, int recovered)
    {
        var group = new ServiceBalancer.Group("web", ServiceBalancer.General, ["a", "b"], true);
        int checks = 0;
        await ServiceBalancer.CheckAsync(group, (_, tag, _) =>
            Task.FromResult(tag != null ? score : ++checks == 3 ? recovered : 0),
            (_, _, _) => throw new InvalidOperationException(), _ => { }, default);
        await Assert.That(checks).IsEqualTo(3);
        await Assert.That(group.Pinned).IsNull();
    }

    [Test]
    public async Task OutageKeepsTwoInFlightAndThreeTotalAndSkipsPinned()
    {
        var group = new ServiceBalancer.Group("web", ServiceBalancer.General, ["a", "b", "c", "d", "e"], true) { Pinned = "b" };
        var seen = new List<string>();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var work = ServiceBalancer.CheckAsync(group, async (_, tag, token) =>
        {
            if (tag == null) return 0;
            seen.Add(tag);
            await gate.Task.WaitAsync(token);
            return 0;
        }, (_, _, _) => Task.CompletedTask, _ => { }, default);
        await Assert.That(string.Join(",", seen)).IsEqualTo("a,c");
        gate.SetResult();
        await work;
        await Assert.That(string.Join(",", seen)).IsEqualTo("a,c,d");
        await Assert.That(group.Pinned).IsNull();
        await Assert.That(group.Cursor).IsEqualTo(4);
    }

    [Test]
    public async Task CancelAfterProbeDoesNotSwitchNewSession()
    {
        using var stop = new CancellationTokenSource();
        var group = General();
        try
        {
            await ServiceBalancer.CheckAsync(group, (_, tag, _) =>
            {
                if (tag != null) stop.Cancel();
                return Task.FromResult(tag != null ? 7 : 0);
            }, (_, _, _) => throw new InvalidOperationException(), _ => { }, stop.Token);
            Assert.Fail("Expected cancellation");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            await Assert.That(group.Pinned).IsNull();
        }
    }

    [Test]
    [Arguments("other", 1, "v1")]
    [Arguments("p", 2, "v1")]
    [Arguments("p", 1, "v2")]
    public async Task HintsAreScopedToProfileNetworkAndRevision(string profile, int network, string revision)
    {
        var history = new ServiceBalancer.History();
        var first = General();
        history.Bind([first], "p", 1, "v1");
        first.Recent.Remember("c", 1);
        var same = General();
        history.Bind([same], "p", 1, "v1");
        await Assert.That(same.Recent.Read(300000)).IsEqualTo("c");
        await Assert.That(same.Recent.Read(300001)).IsNull();
        var changed = General();
        history.Bind([changed], profile, network, revision);
        await Assert.That(changed.Recent.Read(2)).IsNull();
    }

    [Test]
    public async Task RevalidateKnownNodeBeforeAnyOtherCandidate()
    {
        var history = new ServiceBalancer.History();
        var before = General();
        history.Bind([before], "p", 1, "v1");
        await ServiceBalancer.CheckAsync(before, (g, tag, _) => Task.FromResult((tag ?? g.Pinned) == "c" ? 7 : 0),
            (_, _, _) => Task.CompletedTask, _ => { }, default);
        var after = General();
        history.Bind([after], "p", 1, "v1");
        await Assert.That(after.Pinned).IsNull();
        var seen = new List<string>();
        await ServiceBalancer.CheckAsync(after, (_, tag, _) =>
        {
            if (tag != null) seen.Add(tag);
            return Task.FromResult((tag ?? after.Pinned) == "c" ? 7 : 0);
        }, (_, tag, _) =>
        {
            if (seen.Count == 0 || seen[0] != tag) throw new InvalidOperationException();
            return Task.CompletedTask;
        }, _ => { }, default);
        await Assert.That(string.Join(",", seen)).IsEqualTo("c");
        await Assert.That(after.Pinned).IsEqualTo("c");
        await Assert.That(after.LastScore).IsEqualTo(7);
        await Assert.That(after.Selecting).IsFalse();
    }

    [Test]
    [Arguments(2)]
    [Arguments(3)]
    [Arguments(4)]
    [Arguments(18)]
    public async Task OneWorkingMemberInEveryPosition(int count)
    {
        var candidates = Enumerable.Range(0, count).Select(i => i.ToString()).ToArray();
        int control = 0, correct = 0, stale = 0;
        foreach (var active in candidates)
        foreach (var previous in candidates.Prepend(null))
        {
            var group = new ServiceBalancer.Group("pool", ServiceBalancer.General, candidates, true);
            group.Recent.Remember(previous, Environment.TickCount64);
            var tried = new HashSet<string>();
            await ServiceBalancer.CheckAsync(group, (_, tag, _) =>
            {
                if (tag != null && !tried.Add(tag)) throw new InvalidOperationException("Duplicate probe");
                return Task.FromResult((tag ?? group.Pinned) == active ? 7 : 0);
            }, (_, _, _) => Task.CompletedTask, _ => { }, default);
            if (tried.Count > (previous == null ? 3 : 4)) Assert.Fail("Unbounded number of candidates");
            if (group.Pinned == null) continue;
            if (group.Pinned != active) Assert.Fail("Unverified selection");
            if (previous == null) control++;
            else if (previous == active) correct++;
            else stale++;
        }
        await Assert.That(control).IsEqualTo(Math.Min(count, 3));
        await Assert.That(correct).IsEqualTo(count);
        await Assert.That(stale).IsEqualTo(count * Math.Min(count - 1, 3));
    }

    [Test]
    public async Task StaleHintCostsNoNormalSlotOrSecondAttempt()
    {
        var group = General();
        group.Recent.Remember("d", Environment.TickCount64);
        var seen = new List<string>();
        await ServiceBalancer.CheckAsync(group, (_, tag, _) =>
        {
            if (tag != null) seen.Add(tag);
            return Task.FromResult(0);
        }, (_, _, _) => throw new InvalidOperationException(), _ => { }, default);
        await Assert.That(string.Join(",", seen)).IsEqualTo("d,a,b,c");
        await Assert.That(group.Recent.Read(Environment.TickCount64)).IsNull();
        await Assert.That(group.LastScore).IsEqualTo(0);
        await Assert.That(group.Pinned).IsNull();
    }

    [Test]
    public async Task HangingHintCannotDelayWorkingMember()
    {
        var group = General();
        group.Recent.Remember("d", Environment.TickCount64);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var stopped = false;
        await ServiceBalancer.CheckAsync(group, async (_, tag, token) =>
        {
            if (tag == "d")
            {
                try { await Task.Delay(Timeout.Infinite, token); }
                finally { stopped = true; }
            }
            return (tag ?? group.Pinned) == "a" ? 7 : 0;
        }, (_, _, _) => Task.CompletedTask, _ => { }, limit.Token);
        await Assert.That(stopped).IsTrue();
        await Assert.That(group.Pinned).IsEqualTo("a");
        await Assert.That(group.Recent.Read(Environment.TickCount64)).IsEqualTo("a");
    }

    [Test]
    public async Task FailedOverrideKeepsMeasuredCoverageButNoHint()
    {
        var group = General();
        try
        {
            await ServiceBalancer.CheckAsync(group, (_, tag, _) => Task.FromResult(tag == null ? 1 : 7),
                (_, _, _) => throw new IOException(), _ => { }, default);
            Assert.Fail("Expected a failed selection");
        }
        catch (IOException) { }
        await Assert.That(group.LastScore).IsEqualTo(1);
        await Assert.That(group.Pinned).IsNull();
        await Assert.That(group.Selecting).IsFalse();
        await Assert.That(group.Recent.Read(Environment.TickCount64)).IsNull();
    }

    [Test]
    public async Task HealthyNativeSelectionIsNotOverriddenAndPartialResultsAreNeverSaved()
    {
        var group = General();
        group.Recent.Remember("d", Environment.TickCount64);
        await ServiceBalancer.CheckAsync(group, (g, tag, _) =>
        {
            if (tag != null) throw new InvalidOperationException();
            g.Observed = "b";
            return Task.FromResult(7);
        }, (_, _, _) => throw new InvalidOperationException(), _ => { }, default);
        await Assert.That(group.Recent.Read(Environment.TickCount64)).IsEqualTo("b");
        await ServiceBalancer.CheckAsync(group, (_, tag, _) => Task.FromResult(tag == "d" ? 3 : 1),
            (_, _, _) => Task.CompletedTask, _ => { }, default);
        await Assert.That(group.Pinned).IsNull();
        await Assert.That(group.LastScore).IsEqualTo(1);
        await Assert.That(group.Recent.Read(Environment.TickCount64)).IsNull();
    }
}
