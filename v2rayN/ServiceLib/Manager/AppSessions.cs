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
        internal bool Waiting;
    }

    internal sealed record Snapshot(Row[] Rows, int Unknown, int Protected, string? ProtectedName);
    private sealed record Flow(AppOwner? Owner, DateTime Start, bool Udp, ulong Up, ulong Down);
    private readonly object _gate = new();
    private readonly Func<AppOwner, bool> _exited = exited ?? (p => p.Exited());
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private Dictionary<string, Row> _rows = new(Paths);
    private Dictionary<string, Flow> _flows = [];
    private readonly HashSet<AppOwner> _protected = [];
    private int _next, _held, _unknown;
    private long _lastSample = -1;

    internal Snapshot Read()
    {
        lock (_gate) return new([.. _rows.Values.OrderByDescending(r => r.Number == _held).ThenBy(r => r.Name)],
            _unknown, _held, Path.GetFileName(_protected.FirstOrDefault()?.Path));
    }

    internal bool Protect(int number)
    {
        lock (_gate)
        {
            if (_held != 0 || _rows.Values.FirstOrDefault(r => r.Number == number) is not { CanProtect: true } row
                || row.Owners.All(_exited)) return false;
            _protected.UnionWith(row.Owners);
            _held = number;
            row.Waiting = true;
            pause.Protect(new(number, _unknown == 0 ? row.Route : AppRoute.Unknown));
            history.Record(CheckEvent.Protected, app: number);
            return true;
        }
    }

    internal void Release(CheckEvent reason = CheckEvent.Released)
    {
        lock (_gate)
        {
            if (_held == 0) return;
            history.Record(reason, app: _held);
            _protected.Clear();
            _held = 0;
            pause.Protect(null);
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
            else if (StillHeld()) pause.Protect(new(_held, AppRoute.Unknown));
        }
    }

    private bool StillHeld()
    {
        if (_held == 0) return false;
        _protected.RemoveWhere(p => _exited(p));
        if (_protected.Count != 0) return true;
        Release(CheckEvent.AppExited);
        return false;
    }

    // Unknown ownership cannot justify closing a possibly protected flow.
    internal bool CanClose(string id)
    {
        lock (_gate) return _held == 0 || _flows.TryGetValue(id, out var flow)
            && flow.Owner is { Pid: > 0 } owner && !_protected.Contains(owner);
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
            StillHeld();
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
                flows[c.id] = new(owner, c.start, udp, c.upload, c.download);
                if (!rows.TryGetValue(owner.Path, out var row))
                {
                    var previous = _rows.GetValueOrDefault(owner.Path);
                    if (previous != null && !previous.Owners.Contains(owner) && previous.Owners.All(_exited))
                        previous = null;
                    bool held = _protected.Any(o => Paths.Equals(o.Path, owner.Path));
                    row = new(held ? _held : previous?.Number ?? ++_next, owner.Path)
                    {
                        Waiting = previous?.Waiting ?? held
                    };
                    rows.Add(owner.Path, row);
                }
                row.Owners.Add(owner);
                var route = AppRoute.Read(c, progress.Groups);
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
                if (c.download > 0 && c.upload > 0 && !route.Uncertain && route.Affects(CheckScope.Combined)
                    && (c.start.ToUniversalTime() >= timing.Started || direction is Direction.In or Direction.Both))
                    timing.App(direction is Direction.In or Direction.Both);
                (udp ? row.Udp : row.Tcp).Add(direction);
            }
            var events = history.Snapshot();
            var changes = events.Where(e => _lastSample >= 0 && e.Sequence > _lastSample
                && e.Event is CheckEvent.Switched or CheckEvent.Native or CheckEvent.Reverted).ToArray();
            foreach (var row in rows.Values)
            {
                if (row.Number == _held) _protected.UnionWith(row.Owners.Where(o => o.Pid > 0));
                // The first sample after a change spans both routes. Wait for a new counter delta.
                if (changes.Any(e => row.Route.Affects(e.Scope))) row.Waiting = true;
                else if (row.Waiting && row.Tcp.Concat(row.Udp).Any(d => d is Direction.Both or Direction.In))
                {
                    history.Record(CheckEvent.AppReceived, app: row.Number);
                    row.Waiting = false;
                }
            }
            _rows = rows;
            _flows = flows;
            _lastSample = events.FirstOrDefault().Sequence;
            if (_held != 0)
            {
                var guarded = rows.Values.FirstOrDefault(r => r.Number == _held);
                pause.Protect(new(_held, _unknown == 0 && guarded != null ? guarded.Route : AppRoute.Unknown));
            }
        }
    }
}
