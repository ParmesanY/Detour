using System.Numerics;

namespace ServiceLib.Common;

/// <summary>Validate the actual route before overriding an imported Xray balancer. State lives for one core.</summary>
internal sealed class ServiceBalancer
{
    internal sealed record Target(string Url, int Bytes, string MediaType, string Name = "");
    internal static readonly Target[] General =
    [
        new("https://chatgpt.com/", 24 * 1024, "text/html", "ChatGPT"),
        new("https://i.scdn.co/image/ab67616d0000b273e787cffec20aa2a396a61647", 24 * 1024, "image/", "Spotify"),
        new("https://speed.cloudflare.com/__down?bytes=65536", 65536, "application/octet-stream", "Cloudflare"),
    ];
    internal static readonly Target[] Video =
    [
        new("https://www.youtube.com/", 24 * 1024, "text/html", "YouTube"),
        new("https://i.ytimg.com/vi/jNQXAC9IVRw/hqdefault.jpg", 8192, "image/", "YouTube CDN"),
    ];

    internal sealed class Group(string tag, Target[] targets, string[] candidates, bool blockedFallback = false)
    {
        public string Tag => tag;
        public Target[] Targets => targets;
        public string[] Candidates => candidates;
        public bool BlockedFallback => blockedFallback;
        public string? Pinned { get; set; }
        internal string? Observed { get; set; }
        public int Cursor { get; set; }
        internal RecentNode Recent { get; set; } = new();
        internal bool FirstCheck { get; set; } = true;
        internal const int MonitorLost = -2;
        internal volatile int LastScore = -1;
        internal volatile bool Selecting;
        internal volatile bool Interrupted;
        private volatile TaskCompletionSource? _retry;

        internal bool CanRetry => _retry is { Task.IsCompleted: false };
        internal bool RequestRetry() => _retry?.TrySetResult() == true;

        internal async Task WaitForNextAsync(bool first, CancellationToken token)
        {
            var regular = TimeSpan.FromMinutes(2);
            if (LastScore == (1 << Targets.Length) - 1)
            {
                await Task.Delay(regular, token).ConfigureAwait(false);
                return;
            }

            // Give the next batch one early chance if the first three couldn't open a protected pool.
            var delay = first && BlockedFallback && LastScore == 0 && Candidates.Length > 3
                ? TimeSpan.FromSeconds(10) : regular;
            var retry = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _retry = retry;
            try
            {
                await retry.Task.WaitAsync(delay, token).ConfigureAwait(false);
                LastScore = -1;
            }
            catch (TimeoutException) { }
            finally { _retry = null; }
        }
    }

    // Keep at most the two groups of the last profile. No addresses or probe results go to disk.
    internal sealed class History
    {
        private (string Profile, int Network, string Revision) _scope;
        private readonly Dictionary<string, RecentNode> _nodes = [];

        internal void Bind(IReadOnlyList<Group> groups, string profile, int network, string revision)
        {
            var scope = (profile, network, revision);
            if (string.IsNullOrEmpty(profile) || scope != _scope) _nodes.Clear();
            _scope = scope;
            foreach (var group in groups)
            {
                if (_nodes.TryGetValue(group.Tag, out var saved)) group.Recent = saved;
                else _nodes[group.Tag] = group.Recent;
            }
        }
    }

    internal sealed class RecentNode
    {
        private string? _tag;
        private long _until;

        internal void Remember(string? tag, long now)
        {
            _tag = tag;
            _until = now + 5 * 60_000;
        }

        internal string? Read(long now) => now < _until ? _tag : null;
    }

    private readonly BalanceChannel _channel;
    internal int Port => _channel.Port;
    internal void ObserveAccess(string line) => _channel.ObserveAccess(line);
    internal IReadOnlyList<Group> Groups { get; }
    // Give native probes a head start. A protected pool cannot carry traffic while it is empty.
    internal TimeSpan InitialDelay => TimeSpan.FromSeconds(Groups is [{ BlockedFallback: true }] ? 2 : 5);

    private ServiceBalancer(BalanceChannel channel, List<Group> groups)
    {
        _channel = channel;
        Groups = groups;
    }

    internal void ResetAfterRestart()
    {
        foreach (var group in Groups)
        {
            group.Pinned = null;
            group.Observed = null;
            group.Cursor = 0;
            group.FirstCheck = true;
            group.LastScore = -1;
            group.Selecting = false;
            group.Interrupted = false;
        }
    }

    // Only the generated copy, after LocalProxyGuard has finished with the user-facing inbounds.
    internal static ServiceBalancer? Attach(JsonObject root) => Attach(root, out _);

    internal static ServiceBalancer? Attach(JsonObject root, out bool emptyBlockedPool)
    {
        emptyBlockedPool = false;
        if (root["api"] != null || root["inbounds"] is not JsonArray inbounds ||
            root["routing"] is not JsonObject routing || routing["rules"] is not JsonArray rules ||
            routing["balancers"] is not JsonArray balancers || root["outbounds"] is not JsonArray exits ||
            root["burstObservatory"] is not JsonObject burst ||
            burst["subjectSelector"] is not JsonArray monitored || burst["pingConfig"] is not JsonObject ping) return null;

        // A single leastLoad pool can serve both pages and video.
        var singlePool = CustomConfigObservatory.IsSinglePool(balancers, ping);
        if (!singlePool && !CustomConfigObservatory.IsPreset(ping, "6s", "1m")) return null;

        var defaultTag = CustomConfigObservatory.DefaultGroup(rules);
        var groups = new List<Group>();
        foreach (var balancer in balancers.OfType<JsonObject>())
        {
            if (balancer["tag"]?.ToString() is not { Length: > 0 } tag ||
                balancer["strategy"] is not JsonObject strategy ||
                strategy["type"]?.ToString() is not ("leastPing" or "leastLoad") ||
                balancer["selector"] is not JsonArray selectors) continue;

            var video = rules.OfType<JsonObject>().Any(rule => rule["balancerTag"]?.ToString() == tag &&
                rule["domain"] is JsonArray domains && domains.Any(d => d?.ToString() is "geosite:youtube" or "domain:youtube.com"));
            if (tag != defaultTag && !video) continue;
            if (singlePool && (tag != defaultTag || strategy["type"]?.ToString() != "leastLoad")) continue;
            var candidates = exits.OfType<JsonObject>()
                .Where(e => e["protocol"]?.ToString() is "vless" or "vmess" or "trojan" or "shadowsocks" ||
                    (singlePool && e["protocol"]?.ToString() == "hysteria"))
                .Select(e => e["tag"]?.ToString()).OfType<string>()
                .Where(t => CustomConfigObservatory.Matches(monitored, t) && CustomConfigObservatory.Matches(selectors, t))
                .Distinct(StringComparer.Ordinal).ToArray();
            var blocked = singlePool && balancer["fallbackTag"]?.ToString() is { Length: > 0 } fallback &&
                exits.OfType<JsonObject>().Any(e => e["tag"]?.ToString() == fallback && e["protocol"]?.ToString() == "blackhole");
            if (blocked && !exits.OfType<JsonObject>().Any(e => e["tag"]?.ToString() is { } name &&
                    CustomConfigObservatory.Matches(selectors, name)))
                emptyBlockedPool = true;
            if (candidates.Length is < 2 or > 64) continue;
            Random.Shared.Shuffle(candidates);
            Target[] targets = singlePool ? [.. General, .. Video] : (tag == defaultTag ? General : Video).ToArray();
            // Concurrent access records can identify a group only when its targets are unique.
            if (groups.Any(g => g.Targets.Intersect(targets).Any())) return null;
            groups.Add(new Group(tag, targets, candidates, blocked));
        }
        if (groups.Count is 0 or > 2) return null;
        var channel = new BalanceChannel();
        channel.Configure(root, inbounds, rules, groups);
        return new ServiceBalancer(channel, groups);
    }

    internal async Task MonitorAsync(Func<bool> ownsPort, Action<string> log, CancellationToken token)
    {
        try
        {
            await Task.Delay(InitialDelay, token).ConfigureAwait(false);
            await Task.WhenAll(Groups.Select(RunGroupAsync)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }

        async Task RunGroupAsync(Group group)
        {
            while (ownsPort())
            {
                token.ThrowIfCancellationRequested();
                var first = group.FirstCheck;
                try
                {
                    await CheckAsync(group, log, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    log($"Auto service check failed ({ex.GetType().Name})");
                }
                await group.WaitForNextAsync(first, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            group.LastScore = Group.MonitorLost;
        }
    }

    internal Task CheckAsync(Group group, Action<string> log, CancellationToken token)
        => CheckAsync(group, _channel.MeasureAsync, _channel.SelectAsync, log, token);

    internal Task<int> MeasureCurrentAsync(Group group, CancellationToken token)
        => _channel.MeasureAsync(group, null, token);

    // A bit denotes a service that provided actual payload. A replacement must keep every working
    // service and restore at least one other. Never move a whole group on a single positive signal.
    internal static async Task CheckAsync(Group group,
        Func<Group, string?, CancellationToken, Task<int>> measure,
        Func<Group, string?, CancellationToken, Task> select, Action<string> log, CancellationToken token)
    {
        try
        {
            await CheckGroupAsync(group, measure, select, log, token).ConfigureAwait(false);
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            group.Recent.Remember(null, 0);
            if (!group.Selecting || group.LastScore < 0) group.LastScore = 0;
            throw;
        }
        finally
        {
            group.Selecting = false;
        }
    }

    private static async Task CheckGroupAsync(Group group,
        Func<Group, string?, CancellationToken, Task<int>> measure,
        Func<Group, string?, CancellationToken, Task> select, Action<string> log, CancellationToken token)
    {
        var all = (1 << group.Targets.Length) - 1;
        var recent = group.FirstCheck ? group.Recent.Read(Environment.TickCount64) : null;
        group.FirstCheck = false;
        if (recent == group.Pinned || !group.Candidates.Contains(recent)) recent = null;

        async Task<int> Current()
        {
            var score = await measure(group, null, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            group.LastScore = score;
            group.Recent.Remember(score == all ? group.Pinned ?? group.Observed : null, Environment.TickCount64);
            return score;
        }
        var current = await Current().ConfigureAwait(false);
        if (current == all) return;
        // A transient failure, or native Xray recovery, shouldn't cause a pin.
        current |= await Current().ConfigureAwait(false);
        if (current == all) return;

        group.Selecting = true;
        // A one-shot hint races the usual search. A stale hint cannot cost one of its three slots.
        var width = recent != null || current == 0 && group.BlockedFallback ? 2 : 1;
        int tried = 0, remaining = group.Candidates.Length;
        var best = current;
        // Compare coverage counts, but require every service already working on the live route.
        bool Improves(int score, int baseline) => (score & current) == current
            && BitOperations.PopCount((uint)score) > Math.Max(1, BitOperations.PopCount((uint)baseline));
        string? next = null;
        using var checks = CancellationTokenSource.CreateLinkedTokenSource(token);
        async Task<(string Tag, int Score)> Probe(string tag)
            => (tag, await measure(group, tag, checks.Token).ConfigureAwait(false));
        var pending = new List<Task<(string Tag, int Score)>>(width);
        try
        {
            if (recent != null)
            {
                token.ThrowIfCancellationRequested();
                pending.Add(Probe(recent));
            }
            while (best != all)
            {
                while (pending.Count < width && tried < 3 && !pending.Any(p => p.IsCompleted) && remaining-- > 0)
                {
                    token.ThrowIfCancellationRequested();
                    var tag = group.Candidates[group.Cursor];
                    group.Cursor = (group.Cursor + 1) % group.Candidates.Length;
                    if (tag == group.Pinned || tag == recent) continue;
                    pending.Add(Probe(tag));
                    tried++;
                }
                if (pending.Count == 0) break;
                var done = await Task.WhenAny(pending).ConfigureAwait(false);
                pending.Remove(done);
                var (candidate, score) = await done.ConfigureAwait(false);
                if (!Improves(score, best)) continue;
                best = score;
                next = candidate;
            }
        }
        finally
        {
            if (pending.Count > 0)
            {
                checks.Cancel();
                try { await Task.WhenAll(pending).ConfigureAwait(false); }
                catch (OperationCanceledException) when (checks.IsCancellationRequested) { }
            }
        }
        if (next == null && (current != 0 || group.Pinned == null)) return;
        token.ThrowIfCancellationRequested();
        // Even a sequential search can finish after the current route recovers.
        current |= await Current().ConfigureAwait(false);
        if (current != 0 && (current == best || (current & best) != current)) return;
        var fallback = current == 0 ? null : group.Pinned;
        async Task<int> Apply(string? tag)
        {
            token.ThrowIfCancellationRequested();
            await select(group, tag, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            group.Pinned = tag;
            group.Observed = null;
            group.LastScore = -1;
            group.Recent.Remember(null, 0);
            // A successful routing RPC doesn't guarantee a working path through the group.
            return await Current().ConfigureAwait(false);
        }
        int verified;
        try { verified = await Apply(next).ConfigureAwait(false); }
        catch (Exception) when (next != null && group.Pinned == next && !token.IsCancellationRequested)
        {
            await Apply(fallback).ConfigureAwait(false);
            throw;
        }
        if (next != null && !Improves(verified, current))
        {
            await Apply(fallback).ConfigureAwait(false);
            log("Auto: group check did not confirm an improvement, reverted switch");
            return;
        }
        log(next == null ? "Auto: no verified replacement, restored native selection"
            : $"Auto: verified service coverage {BitOperations.PopCount((uint)current)} -> {BitOperations.PopCount((uint)verified)}/{group.Targets.Length}");
    }
}
