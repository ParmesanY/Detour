namespace ServiceLib.ViewModels;

public sealed partial class NetworkChecksViewModel : ReactiveObject, IDisposable
{
    private readonly CoreManager _core = CoreManager.Instance;
    private readonly Config _config = AppManager.Instance.Config;
    private readonly Timer _timer;
    private readonly IDisposable _changes;
    private ConnectionProgress? _current;
    public ReactiveCommand<RxVoid, RxVoid> PauseSwitchesCmd { get; }
    [Reactive] public partial string PauseCaption { get; set; } = "";

    public string[] Modes { get; } = Enum.GetValues<ServiceCheckMode>().Select(AppText.CheckMode).ToArray();
    [Reactive] public partial int ModeIndex { get; set; }
    [Reactive] public partial string ModeHint { get; set; } = "";
    [Reactive] public partial string Usage { get; set; } = "";
    [Reactive] public partial string Timeline { get; set; } = "";
    [Reactive] public partial string Status { get; set; } = "";
    [Reactive] public partial IReadOnlyList<CheckGroupViewModel> Groups { get; set; } = [];

    public NetworkChecksViewModel()
    {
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
        foreach (var row in Groups) row.Refresh(_core.CanCheck(current!));
        var hint = AppText.CheckModeHint(_config.ServiceChecks);
        var pause = SwitchPause.Instance.Current;
        ModeHint = pause.Held ? hint + Environment.NewLine + (pause.Game ? AppText.ChecksGame : AppText.ChecksHeld) : hint;
        Usage = Utils.FormatBytes(_core.Checks.Bytes);
        Timeline = CheckReport.History(_core.Checks);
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
    private readonly ServiceBalancer.Group _group;
    public string Name => AppText.CheckName(_group.Scope);
    public ReactiveCommand<RxVoid, RxVoid> RetryCmd { get; }
    [Reactive] public partial bool CanCheck { get; set; }
    [Reactive] public partial string Summary { get; set; } = "";
    [Reactive] public partial string Details { get; set; } = "";
    [Reactive] public partial string Problems { get; set; } = "";
    [Reactive] public partial string ActionText { get; set; } = "";
    [Reactive] public partial string ButtonText { get; set; } = "";

    internal CheckGroupViewModel(ServiceBalancer.Group group)
    {
        _group = group;
        RetryCmd = ReactiveCommand.Create(() =>
        {
            CoreManager.Instance.RequestCheck(group);
            CanCheck = false;
        }, this.WhenAnyValue(x => x.CanCheck));
    }

    internal void Refresh(bool active)
    {
        Summary = CheckReport.Summary(_group);
        Details = CheckReport.Details(_group);
        Problems = CheckReport.Problems(_group);
        ButtonText = _group.Held ? AppText.ChecksOnly : AppText.ChecksRun;
        ActionText = !_group.Checking && _group.Episode is { } episode ? CheckReport.ActionText(episode) : "";
        CanCheck = active && _group.CanCheck;
    }
}
