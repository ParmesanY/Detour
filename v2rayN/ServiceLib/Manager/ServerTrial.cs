namespace ServiceLib.Manager;

/// <summary>One foreground trial. Nothing here is scheduled outside the comparison window.</summary>
internal sealed class ServerTrial
{
    internal enum Phase { Preview, Switching, Running, Unconfirmed, Returning, Kept, Returned, Stopped, ReturnFailed }
    internal enum Block { None, Offline, Route, Protected, Changed, Missing, Unanswered, Storage, Target, Pinned }

    internal sealed record State(string Profile, long Revision, int Generation, string? Link, long Protection,
        RuleEdit.Snapshot Rules, string Target, ConnectionProgress.Timing? Timing, bool Connected, bool Ready,
        bool Held, AppSessions.Snapshot Apps)
    {
        internal string? RoutingId { get; init; }

        internal static State Read(Config config)
        {
            var core = CoreManager.Instance;
            var current = core.Progress;
            var pause = SwitchPause.Instance.Current;
            var network = NetworkResumeManager.Instance;
            return new(config.IndexId, config.RecoveryRevision, network.NetworkGeneration,
                NetworkResumeManager.PhysicalLink(out _), pause.Revision, RuleEdit.Snapshot.Read(config),
                config.SpeedTestItem.SpeedPingTestUrl, current?.Times,
                core.ChecksConnected && !KillSwitchManager.Instance.IsEngaged && !network.IsRecovering && !network.MissingLink,
                current is { Tun: true, Groups.Count: 0, Phase: ConnectionProgress.Stage.Checking }
                    && current.Profile == config.IndexId && !core.HasCoreDied && core.StartupComplete
                    && config.TunModeItem.EnableTun && config.EmergencyItem?.Active != true,
                pause.ProfileHeld || GameModeManager.Instance.HoldsServer, core.Apps.Read())
                { RoutingId = config.RoutingBasicItem?.RoutingIndexId };
        }

        internal Block Safety => Held || Apps.Protected.Length > 0 ? Block.Protected
            : !Connected || Link == null ? Block.Offline
            : !Ready || Apps.Unknown != 0 || Apps.Rows.Any(a => a.Route.Uncertain || !a.CanProtect)
                ? Block.Route : Block.None;

        internal Block Check(State previous, string expected, bool switched)
        {
            if (Safety is Block.Offline or Block.Protected) return Safety;
            int step = switched ? 1 : 0;
            // Each committed profile change increments both counters exactly once, including a return.
            if (Profile != expected || Revision != previous.Revision + step || Generation != previous.Generation + step
                || Rules != previous.Rules || RoutingId != previous.RoutingId || Protection != previous.Protection || Target != previous.Target
                || Link != previous.Link || (Timing == previous.Timing) == switched) return Block.Changed;
            return Safety;
        }
    }

    internal sealed class Change(ProfileItem target, Func<bool> current, Func<Task<bool>> confirm)
    {
        internal ProfileItem Target => target;
        internal bool Applied { get; private set; }
        internal bool Current() => !Applied && current();

        // Called only inside CoreManager's gate, after the queue and config build.
        internal async Task<bool> CommitAsync(Config config)
        {
            if (!Current() || !await confirm() || !Current()) return false;
            config.IndexId = Target.IndexId;
            Applied = true;
            return true;
        }
    }

    internal sealed record Review(string Summary, string[] Services, string[] Media);
    private readonly ProfileItem _source, _destination;
    private readonly string[] _pins;
    private string[]? _routes;
    private readonly Func<Change, Task<bool>> _reload;
    private readonly Func<State> _read;
    private readonly string _first, _second;
    private State _owner;
    private long _until, _observed;
    internal Func<long> Now { get; init; } = () => Environment.TickCount64;
    internal Func<Task<int>> Probe { get; init; } = () =>
        ClashApiManager.Instance.ProbeDelay(Global.ProxyTag, 4000).WaitAsync(TimeSpan.FromSeconds(6));
    internal Func<Task<bool>> Recheck { get; init; } = () => SwitchPause.Instance.ConfirmAsync(default, recheckApp: true);
    internal Func<IEnumerable<string>, Task<Dictionary<string, ProfileItem>>> Profiles { get; init; }
        = ids => AppManager.Instance.GetProfileItemsByIndexIdsAsMap(ids);

    internal ServerTrial(Config config, ProfileItem source, ProfileItem destination, Func<Change, Task<bool>> reload,
        Func<State>? read = null)
    {
        _source = source;
        _destination = destination;
        _first = JsonUtils.Serialize(source, false);
        _second = JsonUtils.Serialize(destination, false);
        _reload = reload;
        _read = read ?? (() => State.Read(config));
        _owner = _read();
        BeforeApps = _owner.Apps;
        lock (ConnectionRulesManager.RulesLock)
        {
            _pins = (config.ConnectionRules ?? []).Where(r => r.Enabled && r.Mode != EConnectionMode.Block
                    && (config.ConnectionRulesOverride ?? r.Mode) == EConnectionMode.Vpn && !string.IsNullOrWhiteSpace(r.Server))
                .Select(r => r.Server!).Distinct().ToArray();
        }
        Reason = _owner.Safety;
        if (_owner.Profile != source.IndexId || source.IndexId == destination.IndexId
            || !QualityProbe.Supported(source) || !QualityProbe.Supported(destination)
            || _first.Length == 0 || _second.Length == 0) Reason = Block.Route;
        // sing-box substitutes a different URL when given a plain HTTP target.
        if (Reason == Block.None && (!Uri.TryCreate(_owner.Target, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0)) Reason = Block.Target;
    }

    internal Phase Status { get; private set; }
    internal Block Reason { get; private set; }
    internal AppSessions.Snapshot BeforeApps { get; }
    internal string Original => ServerPanorama.DisplayName(_source.Remarks, _source.ConfigType);
    internal string Candidate => ServerPanorama.DisplayName(_destination.Remarks, _destination.ConfigType);
    internal int Seconds => (int)Math.Clamp((_until - Now() + 999) / 1000, 0, 30);
    internal int? Before { get; private set; }
    internal int? After { get; private set; }
    internal int? Back { get; private set; }
    internal HashSet<string> Received { get; } = [];
    internal HashSet<string> Services { get; } = [];
    internal HashSet<string> Media { get; } = [];
    internal bool Pending => Status is Phase.Running or Phase.Unconfirmed;
    internal bool Busy => Status is Phase.Switching or Phase.Returning;

    private bool Current()
    {
        var state = _read();
        var reason = state.Check(_owner, _owner.Profile, false);
        if (reason != Block.None) { Reason = reason; return false; }
        if (Status == Phase.Switching && state.Apps.Rows.Any(row => row.Route.Affects(CheckScope.Combined)
            && !BeforeApps.Rows.Any(a => a.Number == row.Number && a.Route == row.Route && a.Owners.SetEquals(row.Owners))))
        {
            Reason = Block.Changed;
            return false;
        }
        return true;
    }

    internal static string? FixedServer(string name, ProfileItem first, ProfileItem second,
        IReadOnlyList<ServiceServerResolver.Candidate> candidates)
    {
        if (ConnectionRuleParser.IsAutoServer(name) || ServiceServerResolver.SplitList(name).Count != 1) return null;
        var before = ServiceServerResolver.Lookup(name, first.Subid, candidates).Server;
        var after = ServiceServerResolver.Lookup(name, second.Subid, candidates).Server;
        return before is { Delay: >= 0 } && before.IndexId == after?.IndexId ? before.IndexId : null;
    }

    internal async Task<bool> CheckPinsAsync()
    {
        if (_pins.Length == 0) return true;
        var (items, candidates) = await ServiceServerResolver.LoadCandidatesAsync(false);
        var routes = new List<string>();
        foreach (var name in _pins)
        {
            var id = FixedServer(name, _source, _destination, candidates);
            if (id == null) { Reason = Block.Pinned; return false; }
            routes.Add(JsonUtils.Serialize(items.First(p => p.IndexId == id), false));
        }
        _routes ??= routes.ToArray();
        if (!_routes.SequenceEqual(routes)) { Reason = Block.Changed; return false; }
        return true;
    }

    private async Task<bool> ConfirmAsync()
    {
        if (!Current()) return false;
        if (!await Recheck())
        {
            Reason = _read().Safety is Block.Protected ? Block.Protected : Block.Route;
            return false;
        }
        if (!await CheckPinsAsync()) return false;
        var profiles = await Profiles([_source.IndexId, _destination.IndexId]);
        if (!profiles.TryGetValue(_source.IndexId, out var first) || !profiles.TryGetValue(_destination.IndexId, out var second)
            || JsonUtils.Serialize(first, false) != _first || JsonUtils.Serialize(second, false) != _second)
        {
            Reason = Block.Missing;
            return false;
        }
        return Current();
    }

    private async Task<int> ReplyAsync()
    {
        try { return await Probe(); }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or HttpRequestException) { return -1; }
    }

    private void Observe()
    {
        foreach (var row in _read().Apps.Rows)
        {
            foreach (var ((id, _, media), received) in row.Services)
            {
                if (received == default) continue;
                Received.Add(row.Name);
                if (id == null) continue;
                Services.Add(id);
                if (media) Media.Add(id);
            }
        }
    }

    internal async Task StartAsync()
    {
        if (Status != Phase.Preview || Reason != Block.None) return;
        Status = Phase.Switching;
        try
        {
            if (!await ConfirmAsync()) return;
            Before = await ReplyAsync();
            if (Before <= 0) { Reason = Block.Unanswered; return; }
            await MoveAsync(_destination, false);
        }
        finally { if (Status == Phase.Switching) Status = Phase.Stopped; }
    }

    private async Task MoveAsync(ProfileItem target, bool returning)
    {
        if (!Current()) return;
        Reason = Block.None;
        var change = new Change(target, Current, ConfirmAsync);
        bool loaded = await _reload(change);
        if (!change.Applied) { if (Reason == Block.None) Reason = Block.Changed; return; }
        var state = _read();
        Reason = state.Check(_owner, target.IndexId, true);
        if (Reason != Block.None) return;
        _owner = state;
        var reply = await ReplyAsync();
        if (!Current()) return;
        if (returning) Back = reply;
        else After = reply;
        if (!loaded || reply <= 0)
        {
            Reason = loaded ? Block.Unanswered : Block.Storage;
            if (!returning) Status = Phase.Unconfirmed;
            return;
        }
        if (returning) { Status = Phase.Returned; return; }
        Observe();
        _observed = Now();
        _until = _observed + 30_000;
        Status = Phase.Running;
    }

    private bool MayFinish()
    {
        if (!Pending) return false;
        // The UI can resume before the network watcher has reported sleep.
        if (Status == Phase.Running && NetworkResumeManager.IsSleepGap(TimeSpan.FromMilliseconds(500),
                TimeSpan.FromMilliseconds(Now() - _observed))) Reason = Block.Changed;
        else if (Current())
        {
            _observed = Now();
            Observe();
            return true;
        }
        Status = Phase.Stopped;
        return false;
    }

    internal async Task TickAsync()
    {
        if (!MayFinish()) return;
        if (Status == Phase.Running && Seconds == 0) await FinishAsync(false);
    }

    internal async Task FinishAsync(bool keep)
    {
        if (!MayFinish()) return;
        if (keep && (Status != Phase.Running || Seconds > 0))
        {
            Status = Status == Phase.Running ? Phase.Kept : Phase.Stopped;
            return;
        }
        Status = Phase.Returning;
        try { await MoveAsync(_source, true); }
        finally { if (Status == Phase.Returning) Status = Phase.ReturnFailed; }
    }
}
