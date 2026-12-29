namespace ServiceLib.ViewModels;

public sealed partial class NetworkChecksViewModel : ReactiveObject, IDisposable
{
    private readonly CoreManager _core = CoreManager.Instance;
    private readonly Config _config = AppManager.Instance.Config;
    private readonly Timer _timer;
    private readonly IDisposable _changes;
    private ConnectionProgress? _current;
    private int? _focus;
    public void FocusSession(int? number)
    {
        _focus = number;
        Refresh();
    }
    public ReactiveCommand<RxVoid, RxVoid> PauseSwitchesCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ReleaseCmd { get; }
    [Reactive] public partial string PortTime { get; set; } = "";
    [Reactive] public partial string RouteTime { get; set; } = "";
    [Reactive] public partial string AppTime { get; set; } = "";
    [Reactive] public partial string ProtectionHint { get; set; } = "";
    [Reactive] public partial string AppHint { get; set; } = "";
    [Reactive] public partial string Protection { get; set; } = "";
    [Reactive] public partial IReadOnlyList<AppSessionViewModel> Sessions { get; set; } = [];
    [Reactive] public partial string PauseCaption { get; set; } = "";

    public string[] Modes { get; } = Enum.GetValues<ServiceCheckMode>().Select(AppText.CheckMode).ToArray();
    [Reactive] public partial int ModeIndex { get; set; }
    [Reactive] public partial string ModeHint { get; set; } = "";
    [Reactive] public partial string Usage { get; set; } = "";
    [Reactive] public partial string UsageHint { get; set; } = "";
    [Reactive] public partial string Timeline { get; set; } = "";
    [Reactive] public partial string Status { get; set; } = "";
    [Reactive] public partial IReadOnlyList<CheckGroupViewModel> Groups { get; set; } = [];

    public NetworkChecksViewModel()
    {
        ReleaseCmd = ReactiveCommand.Create(() =>
        {
            _core.Apps.Release();
            Refresh();
        });
        PauseSwitchesCmd = ReactiveCommand.Create(() =>
        {
            SwitchPause.Instance.Toggle();
            Refresh();
        });
        ModeIndex = (int)_config.ServiceChecks;
        _changes = this.WhenAnyValue(x => x.ModeIndex).Skip(1).SubscribeAsync(async index =>
        {
            if ((uint)index >= Modes.Length || index == (int)_config.ServiceChecks) return;
            _config.ServiceChecks = (ServiceCheckMode)index;
            _core.Checks.Record(_config.ServiceChecks switch
            {
                ServiceCheckMode.Economy => CheckEvent.Economy,
                ServiceCheckMode.Manual => CheckEvent.Manual,
                _ => CheckEvent.Standard
            });
            _core.RefreshCheckPolicy();
            Refresh();
            if (await ConfigHandler.SaveConfig(_config) != 0) NoticeManager.Instance.Enqueue(AppText.ChecksModeError);
        });
        Refresh();
        _timer = new Timer(_ => RxSchedulers.MainThreadScheduler.Schedule(Refresh), null, 1000, 1000);
    }

    private void Refresh()
    {
        PauseCaption = SwitchPause.Instance.Caption;
        var current = _core.Progress;
        if (!_core.ChecksConnected || current?.Profile != _config.IndexId
            || current?.Phase != ConnectionProgress.Stage.Checking || _core.HasCoreDied
            || NetworkResumeManager.Instance.IsRecovering || KillSwitchManager.Instance.IsEngaged) current = null;

        if (current != _current)
        {
            _current = current;
            Groups = current?.Groups.Select(g => new CheckGroupViewModel(g)).ToArray() ?? [];
        }
        Status = !_core.ChecksConnected ? AppText.ChecksOffline : current == null ? AppText.ChecksPaused
            : current.EmptyBlockedPool ? AppText.StepEmpty : Groups.Count == 0 ? AppText.ChecksNone : "";
        if (_core.ChecksConnected && !KillSwitchManager.Instance.IsEngaged && NetworkResumeManager.Instance.Detail is { Length: > 0 } detail)
            Status = detail;
        var hint = AppText.CheckModeHint(_config.ServiceChecks);
        var pause = SwitchPause.Instance.Current;
        var apps = _core.Apps.Read();
        (PortTime, RouteTime, AppTime) = CheckReport.Timing(current);
        AppHint = current == null ? Status : !current.Tun ? AppText.SessionsTun
            : apps.Unknown > 0 ? string.Format(AppText.SessionsUnknown, apps.Unknown)
            : apps.Rows.Length == 0 ? AppText.SessionsWaiting
            : apps.Rows.Any(a => a.Owners.Count > 0 && !a.CanProtect) ? AppText.SessionsPathOnly : AppText.SessionsHint;
        var held = apps.Rows.Where(a => apps.Protected.Contains(a.Number)).Select(a => $"#{a.Number} {a.Name}");
        Protection = !pause.HasApp ? "" : $"{string.Format(AppText.ProtectedCount, pause.Apps.Length)} · {string.Join(", ", held)}";
        ProtectionHint = pause.Apps.Any(a => a.Route.Uncertain) ? AppText.ProtectUnknown : AppText.ProtectHint;
        var rows = current?.Tun == true ? apps.Rows : apps.Rows.Where(a => apps.Protected.Contains(a.Number)).ToArray();
        if (_focus.HasValue) rows = rows.OrderByDescending(r => r.Number == _focus).ToArray();
        if (!Sessions.Select(r => r.Number).SequenceEqual(rows.Select(r => r.Number)))
            Sessions = rows.Select(r => r.Number).Select(number => new AppSessionViewModel(number, release =>
            {
                if (release) _core.Apps.Release(number);
                else _core.Apps.Protect(number);
                Refresh();
            })).ToArray();
        var active = current != null && _core.CanCheck(current);
        for (int i = 0; i < rows.Length; i++) Sessions[i].Refresh(rows[i], apps, pause, current?.Groups ?? [], active);
        foreach (var row in Groups) row.Refresh(active, apps, pause);
        ModeHint = pause.Held ? hint + Environment.NewLine + (pause.Game ? AppText.ChecksGame : AppText.ChecksHeld) : hint;
        Usage = Utils.FormatBytes(_core.Checks.Bytes);
        UsageHint = _core.Checks.Skipped > 0
            ? AppText.ChecksScope + Environment.NewLine + string.Format(AppText.ChecksSkipped, _core.Checks.Skipped)
            : AppText.ChecksScope;
        var events = CheckReport.History(_core.Checks);
        Timeline = ServiceJournal.Instance.LastTrial is { } trial ? $"{trial.Summary}\n{events}" : events;
    }

    public string Preview()
    {
        Refresh();
        return CheckReport.Build(_core.Checks, _config.ServiceChecks, _current);
    }

    public void Dispose()
    {
        _timer.Dispose();
        _changes.Dispose();
    }
}

public sealed partial class CheckGroupViewModel : ReactiveObject
{
    internal readonly ServiceBalancer.Group Group;
    private long _revision;
    private bool _recover;
    private AppSessions.Row? _row;
    internal readonly string? ServiceId;
    internal int? AppNumber => _row?.Number;
    public string Name => AppText.CheckName(Group.Scope);
    public ReactiveCommand<RxVoid, RxVoid> RetryCmd { get; }
    [Reactive] public partial bool CanCheck { get; set; }
    [Reactive] public partial string Summary { get; set; } = "";
    [Reactive] public partial string Details { get; set; } = "";
    [Reactive] public partial string Problems { get; set; } = "";
    [Reactive] public partial string ActionText { get; set; } = "";
    [Reactive] public partial string ButtonText { get; set; } = "";
    [Reactive] public partial string Impact { get; set; } = "";

    internal CheckGroupViewModel(ServiceBalancer.Group group, string? service = null)
    {
        Group = group;
        ServiceId = service;
        RetryCmd = ReactiveCommand.Create(() =>
        {
            var pause = SwitchPause.Instance.Current;
            var core = CoreManager.Instance;
            if (pause.Revision == _revision)
            {
                if (_row != null)
                {
                    if (!core.RequestAppCheck(group, _row, _recover, pause, ServiceId)) Summary = AppText.CenterStale;
                }
                else if (Impact == Affected(core.Apps.Read(), pause, group.Scope)) core.RequestCheck(group);
            }
            else Summary = AppText.CenterStale;
            CanCheck = false;
        }, this.WhenAnyValue(x => x.CanCheck));
    }

    internal static string Affected(AppSessions.Snapshot apps, SwitchPause.State pause, params CheckScope[] scopes)
    {
        if (pause.Held) return pause.Game ? AppText.ChecksGame : AppText.ChecksHeld;
        var active = scopes.Where(s => !pause.Holds(s)).ToArray();
        if (pause.HasApp && active.Length == 0)
        {
            var held = pause.Apps.Where(a => scopes.Any(a.Route.Affects)).Select(a => $"#{a.Number}");
            return string.Format(AppText.RouteProtected, string.Join(", ", held));
        }
        var names = apps.Rows.Where(a => active.Any(a.Route.Affects)).Select(a => $"#{a.Number} {a.Name}").ToList();
        if (apps.Unknown > 0) names.Add(AppText.ImpactUnclear);
        return names.Count == 0 ? AppText.NoObservedApps : $"{AppText.RouteImpact} · {string.Join(", ", names)}";
    }

    internal void Refresh(bool active, AppSessions.Snapshot apps, SwitchPause.State pause, AppSessions.Row? row = null)
    {
        _revision = pause.Revision;
        _row = row;
        CanCheck = active && Group.CanCheck;
        if (row != null)
        {
            var plan = apps.Plan(row.Number, Group.Scope, pause, service: ServiceId);
            _recover = plan == AppSessions.Action.Recover && (ServiceId == null || Group.Candidates.Distinct().Skip(1).Any());
            ButtonText = _recover ? AppText.RecoverPath : AppText.ChecksOnly;
            Impact = plan switch
            {
                AppSessions.Action.Recover => _recover ? AppText.PathIndependent : AppText.CenterNoReserve,
                AppSessions.Action.Shared => AppText.PathShared + " " + Affected(apps, pause, Group.Scope),
                AppSessions.Action.Protected => Affected(apps, pause, Group.Scope),
                _ => AppText.PathUncertain
            };
            Summary = Group.Checking || Group.Request?.Number == row.Number && !Group.CanCheck ? AppText.StepLooking
                : Group.DeferredMask == Group.FullScore ? AppText.ChecksDeferred
                : ServiceId != null && row.Results.GetValueOrDefault(Group.Scope)?.Check.ServiceId != ServiceId
                    ? "" : CheckReport.PathResult(row, Group.Scope);
            if (ServiceId != null)
            {
                var media = row.HasService(ServiceId, Group.Scope, true);
                var received = row.Services.GetValueOrDefault((ServiceId, Group.Scope, media)) != default;
                var multiple = apps.Rows.Count(r => r.Services.Keys.Any(s => s.Id == ServiceId)) > 1;
                Details = (multiple ? $"#{row.Number} {row.Name} · " : "") + (media ? AppText.CenterMedia : Name);
                ActionText = received ? AppText.CenterReceived : AppText.CenterWaiting;
            }
            return;
        }
        Impact = Affected(apps, pause, Group.Scope);
        Summary = CheckReport.Summary(Group);
        Details = CheckReport.Details(Group);
        Problems = CheckReport.Problems(Group);
        ButtonText = Group.Held ? AppText.ChecksOnly : Group.Scope == CheckScope.Video ? AppText.ChecksVideo : AppText.ChecksRun;
        ActionText = !Group.Checking && Group.Episode is { } episode ? CheckReport.ActionText(episode) : "";
    }
}

public sealed partial class AppSessionViewModel : ReactiveObject
{
    internal int Number { get; }
    public ReactiveCommand<RxVoid, RxVoid> ProtectCmd { get; }
    [Reactive] public partial string Title { get; set; } = "";
    [Reactive] public partial string Route { get; set; } = "";
    [Reactive] public partial string Traffic { get; set; } = "";
    [Reactive] public partial string ButtonText { get; set; } = "";
    [Reactive] public partial bool CanProtect { get; set; }

    [Reactive] public partial IReadOnlyList<CheckGroupViewModel> Paths { get; set; } = [];
    private bool _held;

    internal AppSessionViewModel(int number, Action<bool> protect)
    {
        Number = number;
        ProtectCmd = ReactiveCommand.Create(() => protect(_held), this.WhenAnyValue(x => x.CanProtect));
    }

    internal void Refresh(AppSessions.Row row, AppSessions.Snapshot apps, SwitchPause.State pause,
        IReadOnlyList<ServiceBalancer.Group> groups, bool active)
    {
        _held = apps.Protected.Contains(Number);
        Title = $"#{Number}   {row.Name}" + (_held ? $" · {AppText.Protected}" : "");
        CanProtect = _held || row.CanProtect;
        ButtonText = _held ? AppText.ReleaseApp : AppText.Protect;
        var affected = groups.Where(g => row.Owners.Count > 0 && row.Route.Affects(g.Scope)).ToArray();
        if (!Paths.Select(p => p.Group).SequenceEqual(affected))
            Paths = affected.Select(g => new CheckGroupViewModel(g)).ToArray();
        foreach (var path in Paths) path.Refresh(active, apps, pause, row);
        static string Protocol(string name, List<AppSessions.Direction> flows)
            => $"{name} × {flows.Count}   " + string.Join(", ", flows.GroupBy(d => d).Select(g =>
                AppText.TrafficDirection(g.Key) + (g.Count() > 1 ? $" × {g.Count()}" : "")));
        var lines = new List<string>();
        if (row.Tcp.Count != 0) lines.Add(Protocol("TCP", row.Tcp));
        if (row.Udp.Count != 0) lines.Add(Protocol("UDP", row.Udp));
        Traffic = string.Join(Environment.NewLine, lines);
        var paths = new List<string>();
        if (row.Route.Uncertain) paths.Add(AppText.RouteUnavailable);
        var mask = row.Route.Paths;
        if ((mask & AppPath.Main) != 0)
        {
            var scopes = groups.Where(g => row.Route.Affects(g.Scope)).Select(g => AppText.CheckName(g.Scope)).ToArray();
            paths.Add(scopes.Length switch
            {
                0 => "VPN", 1 => $"VPN · {AppText.PossibleGroup} — {scopes[0]}", _ => "VPN · " + AppText.SharedRoute
            });
        }
        if (mask.HasFlag(AppPath.Direct)) paths.Add(AppText.ModeDirect);
        if (mask.HasFlag(AppPath.Warp)) paths.Add("WARP");
        if (mask.HasFlag(AppPath.Block)) paths.Add(AppText.ModeBlock);
        if (mask.HasFlag(AppPath.Rule)) paths.Add(AppText.SessionRule);
        var rules = row.Rules.Count == 0 ? AppText.RuleUnavailable : string.Join("  /  ", row.Rules);
        Route = $"{string.Join(" + ", paths)}  ·  {rules}";
    }
}
