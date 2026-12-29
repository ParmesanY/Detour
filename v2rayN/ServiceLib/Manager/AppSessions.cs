namespace ServiceLib.Manager;

/// <summary>One TUN sample for all apps. Only the current poll and live protected processes are retained.</summary>
internal sealed class AppSessions(SwitchPause pause, CheckSession history, Func<AppOwner, bool>? exited = null)
{
    internal enum Direction { New, Idle, Out, In, Both }

    internal sealed class Row(int number, string path)
    {
        internal readonly int Number = number;
        internal readonly string Name = Path.GetFileName(path);
        internal readonly HashSet<AppOwner> Owners = [];
        internal readonly HashSet<string> Rules = [];
        internal readonly List<Direction> Tcp = [], Udp = [];
        internal AppRoute Route;
        internal bool CanProtect => Owners.Count > 0 && Owners.All(p => p.Pid > 0);
        internal readonly HashSet<CheckScope> Scopes = [];
        internal readonly Dictionary<CheckScope, Result> Results = [];
        internal readonly Dictionary<CheckScope, DateTime> Incoming = [];
        internal readonly Dictionary<(string? Id, CheckScope Scope, bool Media), DateTime> Services = [];
        internal bool HasService(string id, CheckScope scope, bool media = false)
            => Services.Keys.Any(s => s.Id == id && s.Scope == scope && (!media || s.Media));
        internal bool Ambiguous;
    }

    internal sealed record Result(CheckSession.Entry Check, bool Attributed, long? DataMs = null, bool NewFlow = false);
    internal enum Action { None, Protected, Shared, Uncertain, Recover }
    internal sealed record Snapshot(Row[] Rows, int Unknown, int[] Protected)
    {
        internal Action Plan(int number, CheckScope scope, SwitchPause.State pause, HashSet<AppOwner>? owners = null,
            string? service = null, bool media = false)
        {
            var row = Rows.FirstOrDefault(r => r.Number == number);
            if (row == null || row.Owners.Count == 0 || !row.Route.Affects(scope)
                || owners != null && !row.Owners.Overlaps(owners)) return Action.None;
            if (service != null && (!row.HasService(service, scope, media)
                || owners != null && !row.Owners.SetEquals(owners))) return Action.None;
            if (pause.Holds(scope) || Protected.Contains(number)) return Action.Protected;
            if (Unknown != 0 || !row.CanProtect || row.Ambiguous || row.Route.Uncertain || !row.Scopes.Contains(scope))
                return Action.Uncertain;
            if (scope == CheckScope.Combined || Rows.Any(other => other != row && other.Route.Affects(scope))
                || service != null && row.Services.Keys.Any(s => s.Scope == scope && s.Id != service))
                return Action.Shared;
            return Action.Recover;
        }
    }

    private sealed record Flow(AppOwner? Owner, DateTime Start, bool Udp, ulong Up, ulong Down, AppRoute Route,
        string? Service, bool Media);
    private readonly object _gate = new();
    private readonly Func<AppOwner, bool> _exited = exited ?? (p => p.Exited());
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private Dictionary<string, Row> _rows = new(Paths);
    private Dictionary<string, Flow> _flows = [];
    private readonly Dictionary<int, HashSet<AppOwner>> _protected = [];
    private readonly HashSet<int> _waiting = [];
    private int _next, _unknown;
    private long _lastSample = -1;

    internal Snapshot Read()
    {
        lock (_gate)
        {
            var rows = _rows.Values.ToList();
            // A quiet protected app must still have a row from which to release it.
            foreach (var (number, owners) in _protected)
                if (rows.All(r => r.Number != number)) rows.Add(new(number, owners.First().Path) { Route = AppRoute.Unknown });
            return new([.. rows.OrderByDescending(r => _protected.ContainsKey(r.Number)).ThenBy(r => r.Name)],
                _unknown, [.. _protected.Keys]);
        }
    }

    internal bool Protect(int number)
    {
        lock (_gate)
        {
            if (_protected.ContainsKey(number) || _rows.Values.FirstOrDefault(r => r.Number == number) is not { CanProtect: true } row)
                return false;
            var owners = row.Owners.Where(o => !_exited(o)).ToHashSet();
            if (owners.Count == 0) return false;
            _protected.Add(number, owners);
            _waiting.Add(number);
            UpdateHolds();
            history.Record(CheckEvent.Protected, app: number);
            return true;
        }
    }

    internal void Release(int? number = null)
    {
        lock (_gate)
        {
            foreach (var id in _protected.Keys.Where(id => number == null || id == number).ToArray())
            {
                _protected.Remove(id);
                _waiting.Remove(id);
                history.Record(CheckEvent.Released, app: id);
            }
            UpdateHolds();
        }
    }

    internal void Reset(bool disconnect = false)
    {
        lock (_gate)
        {
            _rows.Clear();
            _flows.Clear();
            _unknown = 0;
            _lastSample = -1;
            if (disconnect) Release();
            else
            {
                RemoveExited();
                UpdateHolds();
            }
        }
    }

    private void RemoveExited()
    {
        foreach (var (number, owners) in _protected)
        {
            owners.RemoveWhere(o => _exited(o));
            if (owners.Count != 0) continue;
            _protected.Remove(number);
            _waiting.Remove(number);
            history.Record(CheckEvent.AppExited, app: number);
        }
    }

    private void UpdateHolds()
    {
        pause.SetApps(_protected.Select(pair =>
        {
            var row = _rows.GetValueOrDefault(pair.Value.First().Path);
            var known = _unknown == 0 && row?.Number == pair.Key && row.CanProtect;
            return new SwitchPause.AppHold(pair.Key, known ? row!.Route : AppRoute.Unknown);
        }).ToArray());
    }

    // Unknown ownership cannot justify closing a possibly protected flow.
    internal bool CanClose(string id)
    {
        lock (_gate) return _protected.Count == 0 || _flows.TryGetValue(id, out var flow)
            && flow.Owner is { Pid: > 0 } owner && !_protected.Values.Any(owners => owners.Contains(owner));
    }

    internal void Observe(IReadOnlyList<ConnectionItem> items, ConnectionProgress progress,
        Func<ConnectionItem, AppOwner?> resolve, Func<bool> current)
    {
        var timing = progress.Times;
        var owners = items.Where(c => c.metadata?.type is { } type
            && (type.Equals("tun", StringComparison.OrdinalIgnoreCase) || type.StartsWith("tun/", StringComparison.OrdinalIgnoreCase)))
            .Select(c => (Item: c, Owner: c.metadata!.network is "tcp" or "udp" ? resolve(c) : null)).ToArray();
        var ids = new HashSet<string?>();
        var duplicate = items.Where(c => !ids.Add(c.id)).Select(c => c.id).ToHashSet();
        lock (_gate)
        {
            if (!current()) return;
            RemoveExited();
            var flows = new Dictionary<string, Flow>();
            var rows = new Dictionary<string, Row>(Paths);
            _unknown = items.Count(c => string.IsNullOrEmpty(c.metadata?.type));
            foreach (var (c, owner) in owners)
            {
                bool udp = c.metadata!.network == "udp";
                if (string.IsNullOrEmpty(c.id) || c.start == default || duplicate.Contains(c.id))
                {
                    _unknown++;
                    continue;
                }
                // A UDP endpoint can be rebound while the previous flow still appears in the core.
                var last = _flows.GetValueOrDefault(c.id);
                bool same = last?.Start == c.start;
                if (owner == null || same && (last!.Owner != owner || last.Udp != udp))
                {
                    _unknown++;
                    if (same) flows[c.id] = last! with { Owner = null };
                    continue;
                }
                var route = AppRoute.Read(c, progress.Groups);
                var service = ServiceJournal.Identify(c.metadata, out var media)?.Id;
                flows[c.id] = new(owner, c.start, udp, c.upload, c.download, route, service, media);
                if (!rows.TryGetValue(owner.Path, out var row))
                {
                    var previous = _rows.GetValueOrDefault(owner.Path);
                    if (previous != null && !previous.Owners.Contains(owner) && previous.Owners.All(_exited))
                        previous = null;
                    var held = _protected.FirstOrDefault(pair => Paths.Equals(pair.Value.First().Path, owner.Path)).Key;
                    row = new(held != 0 ? held : previous?.Number ?? ++_next, owner.Path);
                    rows.Add(owner.Path, row);
                }
                row.Owners.Add(owner);
                row.Route = row.Route.Merge(route);
                if (c.rule is { Length: > 0 and <= 120 } rule && !rule.Any(char.IsControl)) row.Rules.Add(rule);
                var direction = Direction.New;
                if (same && last!.Up <= c.upload && last.Down <= c.download)
                {
                    direction = (c.upload > last.Up, c.download > last.Down) switch
                    {
                        (true, true) => Direction.Both, (true, false) => Direction.Out,
                        (false, true) => Direction.In, _ => Direction.Idle
                    };
                }
                var path = route.Scope(progress.Groups);
                var key = (service, path, media);
                row.Services.TryAdd(key, default);
                if (path != CheckScope.None && owner.Pid > 0)
                {
                    row.Scopes.Add(path);
                    var start = c.start.ToUniversalTime();
                    if (last?.Route == route && direction is (Direction.In or Direction.Both))
                    {
                        if (start > row.Incoming.GetValueOrDefault(path)) row.Incoming[path] = start;
                        if (service != null && last.Service == service && last.Media == media && start > row.Services[key])
                            row.Services[key] = start;
                    }
                }
                else if (route.Affects(CheckScope.Combined))
                {
                    row.Ambiguous = true;
                    // A plain profile has no balancer scope, but a known main flow can still receive data.
                    if (progress.Groups.Count == 0 && !route.Uncertain && owner.Pid > 0 && last?.Route == route
                        && last.Service == service && last.Media == media && direction is Direction.In or Direction.Both)
                        row.Services[key] = c.start.ToUniversalTime();
                }
                if (c.download > 0 && c.upload > 0 && !route.Uncertain && route.Affects(CheckScope.Combined)
                    && (c.start.ToUniversalTime() >= timing.Started || direction is Direction.In or Direction.Both))
                    timing.App(direction is Direction.In or Direction.Both);
                (udp ? row.Udp : row.Tcp).Add(direction);
            }
            var events = history.Snapshot();
            var changes = events.Where(e => _lastSample >= 0 && e.Sequence > _lastSample
                && (e.Event is CheckEvent.Switched or CheckEvent.Native or CheckEvent.Reverted
                    || e.App != 0 && e.Event is (CheckEvent.Checked or CheckEvent.CheckFailed))).ToArray();
            bool gap = events.Length > 0 && events[^1].Sequence > _lastSample + 1;
            foreach (var (path, row) in rows)
            {
                if (_protected.TryGetValue(row.Number, out var held)) held.UnionWith(row.Owners.Where(o => o.Pid > 0));
                var previous = _rows.GetValueOrDefault(path);
                if (gap || previous?.Number != row.Number || !previous.Owners.Overlaps(row.Owners)) previous = null;
                UpdateResults(row, previous, changes);
            }
            _rows = rows;
            _flows = flows;
            _lastSample = events.FirstOrDefault().Sequence;
            UpdateHolds();
        }
    }

    private void UpdateResults(Row row, Row? previous, CheckSession.Entry[] changes)
    {
        if (_waiting.Contains(row.Number) && row.Tcp.Concat(row.Udp).Any(d => d is Direction.Both or Direction.In))
        {
            _waiting.Remove(row.Number);
            history.Record(CheckEvent.AppReceived, app: row.Number);
        }
        if (previous != null)
            foreach (var (scope, result) in previous.Results)
                if (row.Route.Affects(scope) && (result.Check.ServiceId is not { } id
                    || row.Owners.SetEquals(previous.Owners) && row.Services.ContainsKey((id, scope, result.Check.Media))))
                    row.Results[scope] = result;
        foreach (var change in changes.Reverse())
        {
            var switched = change.Event is CheckEvent.Switched or CheckEvent.Native or CheckEvent.Reverted;
            if (switched ? previous == null || !row.Route.Affects(change.Scope) : change.App != row.Number) continue;
            var known = previous?.Scopes.Contains(change.Scope) == true && !previous.Ambiguous
                && row.Scopes.Contains(change.Scope) && !row.Ambiguous && row.CanProtect;
            if (change.ServiceId is { } id)
                known = known && row.Owners.SetEquals(previous!.Owners)
                    && previous.Services.ContainsKey((id, change.Scope, change.Media))
                    && row.Services.ContainsKey((id, change.Scope, change.Media));
            row.Results[change.Scope] = new(change, known);
        }
        foreach (var (scope, start) in row.Incoming)
        {
            // The first sample spans the change. Only a later delta on this same path counts.
            if (!row.Results.TryGetValue(scope, out var result) || !result.Attributed || result.DataMs != null
                || result.Check.Sequence > _lastSample || row.Ambiguous)
                continue;
            var received = start;
            if (result.Check.ServiceId is { } id)
            {
                received = row.Services.GetValueOrDefault((id, scope, result.Check.Media));
                if (received == default) continue;
            }
            var ms = Math.Max(0, Environment.TickCount64 - result.Check.Tick);
            var fresh = received > result.Check.At.UtcDateTime;
            row.Results[scope] = result with { DataMs = ms, NewFlow = fresh };
            history.Record(fresh ? CheckEvent.NewFlowReceived : CheckEvent.PathReceived,
                app: row.Number, scope: scope, elapsedMs: ms, receiptFor: result.Check);
        }
    }
}
