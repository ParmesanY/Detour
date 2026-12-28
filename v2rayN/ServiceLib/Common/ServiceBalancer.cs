using System.Numerics;

namespace ServiceLib.Common;

/// <summary>Validate the actual route before overriding an imported Xray balancer. State lives for one core.</summary>
internal sealed class ServiceBalancer
{
    internal sealed record Target(string Url, int Bytes, string MediaType, string Name = "");
    internal sealed record Deferral(CheckFailure Reason, DateTimeOffset Until);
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

    internal sealed record AppCheck(int Number, Func<bool>? CanSwitch, string? ServiceId = null, bool Media = false)
    {
        internal long Attempt;
        private readonly long _start = Environment.TickCount64;
        private int _retried;
        internal long ElapsedMs => Environment.TickCount64 - _start;
        internal CheckEvent Outcome { get; set; } = CheckEvent.Checked;
        internal bool Verifying { get; set; }
        internal bool TryRepeatProbe() => CanSwitch?.Invoke() == true && Interlocked.Exchange(ref _retried, 1) == 0;
    }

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
        internal volatile bool Checking;
        internal volatile bool Selecting;
        internal volatile bool Interrupted;
        internal volatile CheckFailure[] Errors = [];
        internal volatile CheckEpisode? Episode;
        private long _nextCheck;
        internal DateTimeOffset? NextCheck => Interlocked.Read(ref _nextCheck) is > 0 and var ticks
            ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
        internal int ProbeFirst = -1;
        internal bool AllDown;
        private readonly Deferral?[] _deferred = new Deferral?[targets.Length];
        internal CheckSession? Session;
        internal volatile ConnectionProgress.Timing? Timing;
        internal SwitchPause Pause { get; set; } = SwitchPause.Instance;
        internal string? OnlyNetwork { get; init; }
        internal CheckScope Scope => Targets.Length == Video.Length ? CheckScope.Video
            : Targets.Length == General.Length ? CheckScope.Web : CheckScope.Combined;
        internal int FullScore => (1 << Targets.Length) - 1;
        private readonly HashSet<string> _tested = new(StringComparer.Ordinal);
        internal volatile int Tested;
        private long _lastSuccess;
        internal DateTimeOffset? LastSuccess => Interlocked.Read(ref _lastSuccess) is > 0 and var ticks
            ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
        private int _healthy;

        internal Deferral? Deferred(int index, DateTimeOffset now)
            => Volatile.Read(ref _deferred[index]) is { } wait && wait.Until > now ? wait : null;

        internal void Defer(int index, CheckFailure reason, DateTimeOffset until)
        {
            lock (_gate)
            {
                if (Deferred(index, until) == null)
                    Volatile.Write(ref _deferred[index], new(reason, until));
            }
        }

        internal int DeferredMask
        {
            get
            {
                var now = DateTimeOffset.UtcNow;
                int mask = 0;
                for (int i = 0; i < _deferred.Length; i++)
                    if (Deferred(i, now) != null) mask |= 1 << i;
                return mask;
            }
        }

        internal void TestedNode(string node)
        {
            if (_tested.Add(node)) Tested = _tested.Count;
        }

        internal bool AlreadyTested(string node) => _tested.Contains(node);

        internal void Measured(int score)
        {
            if (score > 0) Interlocked.Exchange(ref _lastSuccess, DateTime.UtcNow.Ticks);
            if ((Pinned ?? Observed) is { } node) TestedNode(node);
            LastScore = score;
            if (Checking && score != FullScore && Episode == null)
            {
                var failures = Errors.Where(e => e != CheckFailure.None).Distinct().ToArray();
                Episode = new(DateTimeOffset.UtcNow, FullScore ^ score,
                    failures.Length == 1 ? failures[0] : CheckFailure.None, Early);
            }
            // Provisional switches cannot end an incident until the live route is verified.
            if (!Selecting) ConfirmData();
        }

        private void ConfirmData()
        {
            if (LastScore > 0 && Episode is { FirstDataMs: null } episode && (LastScore & episode.Missing) != 0)
                Episode = episode with { FirstDataMs = Math.Max(0, (long)(DateTimeOffset.UtcNow - episode.Started).TotalMilliseconds) };
        }

        internal void Decision(CheckEvent action)
        {
            if (Episode is { } episode) Episode = episode with { Decision = action };
            if (Request != null) Request.Outcome = action;
            Record(action);
        }

        internal void Record(CheckEvent action) =>
            Session?.Record(action, this, Request?.Number ?? 0, elapsedMs: Request?.ElapsedMs ?? -1);

        internal void BeginPass()
        {
            if (Episode?.Resolved == true) Episode = null;
            if (Episode?.Decision == CheckEvent.Held && !Held) Episode = Episode with { Decision = CheckEvent.Checked };
            if (PassRevision == HoldRevision && Tested != Candidates.Length && _healthy == 0) return;
            PassRevision = HoldRevision;
            _tested.Clear();
            Tested = 0;
        }

        internal void CompleteCheck(bool completed)
        {
            _healthy = completed && LastScore == FullScore ? Math.Min(_healthy + 1, 3) : 0;
            if (completed)
            {
                ConfirmData();
                if (Episode is { } episode)
                    Episode = episode with
                    {
                        Rounds = episode.Rounds + 1,
                        Resolved = LastScore == FullScore,
                        Early = episode.Early || Early,
                        Decision = Held && LastScore != FullScore && episode.Decision == CheckEvent.Checked
                            ? CheckEvent.Held : episode.Decision
                    };
                Record(CheckEvent.Checked);
            }
            Checking = false;
        }

        private readonly object _gate = new();
        private CancellationTokenSource? _round;
        private volatile bool _paused;
        internal volatile bool Held;
        internal volatile bool CheckOnly;
        internal AppCheck? Request { get; private set; }
        internal long WarmupUntil;
        internal volatile int HoldRevision;
        internal int PassRevision { get; private set; }
        private string? _firstStall;
        private DateTime _stallAt, _lastEarly;
        internal volatile bool Early;
        private bool _reset;
        private volatile ServiceCheckMode _mode;
        private volatile TaskCompletionSource? _retry;

        internal bool Manual => _mode == ServiceCheckMode.Manual;
        internal bool CanCheck => !_paused && _retry is { Task.IsCompleted: false } && DeferredMask != FullScore;
        internal bool CanRetry => CanCheck && LastScore != FullScore && (LastScore >= 0 || Manual);
        internal bool RequestRetry(bool individual = false, AppCheck? app = null)
        {
            lock (_gate)
            {
                if (!(individual ? CanCheck : CanRetry)) return false;
                Request = app;
                CheckOnly = Held || app is { CanSwitch: null };
                if (app != null)
                {
                    if (CheckOnly) app.Outcome = CheckEvent.AppCheckOnly;
                    Session?.Record(CheckOnly ? CheckEvent.AppCheckOnly : CheckEvent.AppRecovery, this, app.Number);
                }
                return _retry!.TrySetResult();
            }
        }

        internal bool SignalStall(string connection, DateTime now)
        {
            lock (_gate)
            {
                if (Manual || !CanCheck || LastScore < 0
                    || now - _lastEarly < TimeSpan.FromMinutes(1)) return false;
                if (_firstStall == null || now < _stallAt || now - _stallAt > TimeSpan.FromSeconds(10))
                {
                    _firstStall = connection;
                    _stallAt = now;
                    return false;
                }
                if (_firstStall == connection) return false;
                _firstStall = null;
                _lastEarly = now;
                Early = true;
                return _retry!.TrySetResult();
            }
        }

        internal void Configure(ServiceCheckMode mode, bool paused, bool held = false)
        {
            lock (_gate)
            {
                if (Held != held)
                {
                    Held = held;
                    HoldRevision++;
                    if (Selecting && _round != null) _ = _round.CancelAsync();
                    if (!held && !paused && mode != ServiceCheckMode.Manual && CanCheck && NeedsRecheck)
                        _retry?.TrySetResult();
                }
                if (_mode == mode && _paused == paused) return;
                _mode = mode;
                _firstStall = null;
                _reset |= paused;
                if (_round != null && (_retry != null || Manual || paused))
                {
                    // Stop accepting requests before the cancelled wait finishes asynchronously.
                    _retry = null;
                    _ = _round.CancelAsync();
                }
                _paused = paused;
            }
        }

        internal void ResetMeasurements(bool networkChanged)
        {
            _tested.Clear();
            Tested = _healthy = Cursor = 0;
            FirstCheck = true;
            Episode = null;
            _firstStall = null;
            _lastEarly = default;
            Early = false;
            LastScore = -1;
            Observed = null;
            Selecting = Interrupted = false;
            Errors = [];
            if (networkChanged)
            {
                Recent.Remember(null, 0);
                Interlocked.Exchange(ref _lastSuccess, 0);
            }
        }

        // A short-lived unknown flow can widen and narrow the same guard on every TUN poll.
        private bool NeedsRecheck => !FirstCheck && PassRevision != HoldRevision && (LastScore != FullScore || !Pause.HasApp);

        internal TimeSpan? RecoveryDelay => LastScore == 0 && Episode is { Early: true } outage && DeferredMask == 0
            && !Errors.Any(e => e is CheckFailure.Http or CheckFailure.Content)
                ? outage.Rounds switch
                {
                    1 => TimeSpan.FromSeconds(10),
                    2 => TimeSpan.FromSeconds(30),
                    3 => TimeSpan.FromSeconds(60),
                    4 => TimeSpan.FromSeconds(90),
                    _ => null
                } : null;

        internal TimeSpan Delay(bool first, TimeSpan? initial = null)
        {
            if (_paused || Manual) return Timeout.InfiniteTimeSpan;
            if (initial.HasValue) return initial.Value;
            if ((!Held || LastScore == -1) && NeedsRecheck && DeferredMask != FullScore) return TimeSpan.Zero;
            if (first && BlockedFallback && LastScore == 0 && Candidates.Length > 3 && Tested < Candidates.Length
                && DeferredMask != FullScore)
                return TimeSpan.FromSeconds(10);
            var delay = RecoveryDelay ?? TimeSpan.FromMinutes(_mode == ServiceCheckMode.Economy && _healthy >= 3 ? 4 : 2);
            var now = DateTimeOffset.UtcNow;
            bool allDeferred = true;
            TimeSpan? earliest = null;
            for (int i = 0; i < _deferred.Length; i++)
                if (Deferred(i, now) is { } wait)
                {
                    if (earliest == null || wait.Until - now < earliest)
                        earliest = TimeSpan.FromMilliseconds(Math.Ceiling((wait.Until - now).TotalMilliseconds));
                }
                else allDeferred = false;
            return earliest.HasValue && (allDeferred || earliest.Value < delay) ? earliest.Value : delay;
        }

        internal async Task WaitForNextAsync(bool first, CancellationToken token, TimeSpan? initial = null)
        {
            var retry = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Early = false;
            _firstStall = null;
            CheckOnly = false;
            Request = null;
            _retry = retry;
            try
            {
                var delay = Delay(first, initial);
                // A verified SOCKS listener lets us measure sooner, but native selection still gets its full grace.
                WarmupUntil = 0;
                if (initial.HasValue && delay > TimeSpan.FromSeconds(3) && Timing?.PortMs >= 0)
                {
                    WarmupUntil = Environment.TickCount64 + (long)delay.TotalMilliseconds;
                    delay = TimeSpan.FromSeconds(3);
                }
                if (delay != Timeout.InfiniteTimeSpan)
                    Interlocked.Exchange(ref _nextCheck, DateTime.UtcNow.Add(delay).Ticks);
                await retry.Task.WaitAsync(delay, token).ConfigureAwait(false);
                LastScore = -1;
            }
            catch (TimeoutException) { }
            finally
            {
                lock (_gate) _retry = null;
                Interlocked.Exchange(ref _nextCheck, 0);
            }
        }

        internal async Task MonitorAsync(TimeSpan initial, Func<bool> ownsPort, Func<CancellationToken, Task> check,
            Action<string> log, CancellationToken token)
        {
            var first = false;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                using var round = CancellationTokenSource.CreateLinkedTokenSource(token);
                Task wait;
                lock (_gate)
                {
                    if (_reset) ResetMeasurements(networkChanged: true);
                    _reset = false;
                    _round = round;
                    wait = WaitForNextAsync(first, round.Token, FirstCheck ? initial : null);
                }
                try
                {
                    await wait.ConfigureAwait(false);
                    round.Token.ThrowIfCancellationRequested();
                    if (!ownsPort()) break;
                    first = FirstCheck;
                    await check(round.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (round.IsCancellationRequested) { }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    log($"Auto service check failed ({ex.GetType().Name})");
                }
                finally
                {
                    lock (_gate) _round = null;
                }
            }
            token.ThrowIfCancellationRequested();
            LastScore = MonitorLost;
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
            group.ResetMeasurements(networkChanged: false);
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
            // Only a restriction on every rule for a group can exclude a protocol. A host isn't proof.
            var networks = rules.OfType<JsonObject>().Where(r => r["balancerTag"]?.ToString() == tag)
                .Select(r => r["network"]?.ToString()).Distinct().ToArray();
            groups.Add(new Group(tag, targets, candidates, blocked)
            {
                OnlyNetwork = networks is ["tcp"] or ["udp"] ? networks[0] : null
            });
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
            await Task.WhenAll(Groups.Select(group => group.MonitorAsync(InitialDelay, ownsPort,
                ct => CheckAsync(group, _channel.MeasureAsync, _channel.SelectAsync, log, ct, token), log, token))).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    internal Task CheckAsync(Group group, Action<string> log, CancellationToken token)
        => CheckAsync(group, _channel.MeasureAsync, _channel.SelectAsync, log, token);

    internal Task<int> MeasureCurrentAsync(Group group, CancellationToken token)
        => _channel.MeasureAsync(group, null, token);

    // A bit denotes a service that provided actual payload. A replacement must keep every working
    // service and restore at least one other. Never move a whole group on a single positive signal.
    internal static async Task CheckAsync(Group group,
        Func<Group, string?, CancellationToken, Task<int>> measure,
        Func<Group, string?, CancellationToken, Task> select, Action<string> log, CancellationToken token,
        CancellationToken? lifetime = null)
    {
        var completed = false;
        group.Checking = true;
        try
        {
            group.BeginPass();
            await CheckGroupAsync(group, measure, select, log, token, lifetime ?? token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            completed = true;
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            group.Recent.Remember(null, 0);
            if (!group.Selecting || group.LastScore < 0) group.LastScore = 0;
            group.Record(CheckEvent.CheckFailed);
            throw;
        }
        finally
        {
            group.ProbeFirst = -1;
            group.AllDown = false;
            group.Selecting = false;
            group.CompleteCheck(completed);
        }
    }

    private static async Task CheckGroupAsync(Group group,
        Func<Group, string?, CancellationToken, Task<int>> measure,
        Func<Group, string?, CancellationToken, Task> select, Action<string> log, CancellationToken token,
        CancellationToken lifetime)
    {
        var all = group.FullScore;
        var timing = group.Timing;
        var request = group.Request;
        bool Held(bool failedReview = false)
        {
            if (group.CheckOnly) return true;
            if (!failedReview && !group.Held && group.HoldRevision == group.PassRevision
                && request?.CanSwitch?.Invoke() != false) return false;
            if (request != null)
            {
                group.CheckOnly = true;
                request.Outcome = CheckEvent.AppRecheckFailed;
                group.Session?.Record(CheckEvent.AppRecheckFailed, group, request.Number);
            }
            return true;
        }
        var recent = group.FirstCheck ? group.Recent.Read(Environment.TickCount64) : null;
        group.FirstCheck = false;
        if (recent == group.Pinned || !group.Candidates.Contains(recent)) recent = null;

        async Task<int> Current()
        {
            var score = await measure(group, null, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            group.Measured(score);
            if (score > 0 && !group.Selecting) timing?.Route();
            group.Recent.Remember(score == all ? group.Pinned ?? group.Observed : null, Environment.TickCount64);
            return score;
        }
        var recovering = group.RecoveryDelay.HasValue;
        var first = await Current().ConfigureAwait(false);
        if (Held() || (first | group.DeferredMask) == all) return;
        var warmup = group.WarmupUntil - Environment.TickCount64;
        if (warmup > 0 && !group.Manual)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(warmup), token).ConfigureAwait(false);
            if (Held()) return;
        }
        // A total loss was already confirmed on the previous pass. Recheck live before any switch below.
        var repeat = recovering && first == 0 ? 0 : await Current().ConfigureAwait(false);
        // Protect everything seen on either pass. Only one measurement can establish availability.
        var current = first | repeat;
        if (Held() || (current | group.DeferredMask) == all) return;

        if (group.Scope == CheckScope.Combined && first == repeat && BitOperations.PopCount((uint)current) == 4)
            group.ProbeFirst = BitOperations.TrailingZeroCount((uint)(all ^ current));
        group.AllDown = !group.Manual && current == 0 && group.Targets.Length == 5 && group.DeferredMask == 0;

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
            while ((best | group.DeferredMask) != all)
            {
                while (pending.Count < width && tried < 3 && !pending.Any(p => p.IsCompleted) && remaining-- > 0)
                {
                    token.ThrowIfCancellationRequested();
                    var tag = group.Candidates[group.Cursor];
                    group.Cursor = (group.Cursor + 1) % group.Candidates.Length;
                    if (tag == group.Pinned || tag == recent || group.AlreadyTested(tag)) continue;
                    pending.Add(Probe(tag));
                    tried++;
                }
                if (pending.Count == 0) break;
                var done = await Task.WhenAny(pending).ConfigureAwait(false);
                pending.Remove(done);
                var (candidate, score) = await done.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                group.TestedNode(candidate);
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
        if (Held() || (current | group.DeferredMask) == all || next == null && (request != null || current != 0 || group.Pinned == null)) return;
        token.ThrowIfCancellationRequested();
        // Even a sequential search can finish after the current route recovers.
        current |= await Current().ConfigureAwait(false);
        if (Held() || (current | group.DeferredMask) == all || current != 0 && (current == best || (current & best) != current)) return;
        var fallback = current == 0 && request == null ? null : group.Pinned;
        var previous = group.Pinned;
        async Task Switch(string? tag)
        {
            // Finish a routing command even if checks were disabled, so an unverified change can be undone.
            await select(group, tag, lifetime).ConfigureAwait(false);
            group.Pinned = tag;
            group.Observed = null;
            group.LastScore = -1;
            group.Errors = [];
            group.Interrupted = false;
            group.Recent.Remember(null, 0);
        }
        async Task Revert()
        {
            await Switch(fallback).ConfigureAwait(false);
            group.Decision(CheckEvent.Reverted);
            if (!token.IsCancellationRequested) await Current().ConfigureAwait(false);
        }
        int verified;
        try
        {
            token.ThrowIfCancellationRequested();
            var confirmed = await group.Pause.ConfirmAsync(token, request != null).ConfigureAwait(false);
            if (Held(!confirmed) || group.Pause.Current.Holds(group.Scope)) return;
            token.ThrowIfCancellationRequested();
            await Switch(next).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            // A successful routing RPC doesn't guarantee a working path through the group.
            if (request != null) request.Verifying = true;
            try { verified = Held() ? 0 : await Current().ConfigureAwait(false); }
            finally { if (request != null) request.Verifying = false; }
            if (Held())
            {
                await Switch(previous).ConfigureAwait(false);
                group.Decision(CheckEvent.Reverted);
                return;
            }
        }
        catch (Exception) when (!lifetime.IsCancellationRequested && group.Pinned != previous)
        {
            if (token.IsCancellationRequested)
            {
                await Switch(previous).ConfigureAwait(false);
                group.Decision(CheckEvent.Reverted);
            }
            else if (next != null) await Revert().ConfigureAwait(false);
            throw;
        }
        if (next != null && !Improves(verified, current))
        {
            await Revert().ConfigureAwait(false);
            log("Auto: group check did not confirm an improvement, reverted switch");
            return;
        }
        if (verified > 0) timing?.Route();
        group.Decision(next == null ? CheckEvent.Native : CheckEvent.Switched);
        log(next == null ? "Auto: no verified replacement, restored native selection"
            : $"Auto: verified service coverage {BitOperations.PopCount((uint)current)} -> {BitOperations.PopCount((uint)verified)}/{group.Targets.Length}");
    }
}
