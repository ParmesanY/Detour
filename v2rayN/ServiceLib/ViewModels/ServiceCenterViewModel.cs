namespace ServiceLib.ViewModels;

public sealed partial class ServiceCard(ConnectionPreset preset) : ReactiveObject
{
    internal ConnectionPreset Preset { get; } = preset;
    public string Name => Preset.Name;
    public string Host => SiteCheckManager.ServiceProbeHost(Preset);
    public string? Glyph => Preset.Id switch
    {
        "youtube" => "M5 4 H19 Q23 4 23 8 V16 Q23 20 19 20 H5 Q1 20 1 16 V8 Q1 4 5 4 Z M10 8 L16 12 L10 16 Z",
        "telegram" => "M1 11 L23 2 L19 22 L12 16 L8 20 L8 14 L18 7 L6 13 Z",
        "discord" => "M2 12 A10 10 0 0 1 22 12 V17 Q22 22 17 22 H12 V20 H17 Q20 20 20 17 H16 V11 H20 A8 8 0 0 0 4 11 H8 V18 H5 Q2 18 2 15 Z",
        "steam" => "M8 5 H16 Q21 5 22 12 L23 17 Q22 22 18 19 L15 16 H9 L6 19 Q2 22 1 17 L2 12 Q3 5 8 5 Z M5 10 H7 V8 H9 V10 H11 V12 H9 V14 H7 V12 H5 Z M15 11 H17 V13 H15 Z M18 8 H20 V10 H18 Z",
        _ => null
    };
    public string Mark => Glyph != null ? "" : Preset.Id switch
    {
        "openai" => "AI", "twitter" => "X", "whatsapp" => "WA", "gemini" => "GE",
        _ => Name[..Math.Min(2, Name.Length)].ToUpperInvariant(),
    };
    [Reactive] public partial string Status { get; set; } = "";
    [Reactive] public partial bool Attention { get; set; }
}

public sealed record ServiceEndpointRow(string Name, string Reply, bool Failed);

public sealed record AutoServiceRule(SiteAutoFixPolicy.AddedRule Rule)
{
    public string Label => $"{Rule.Target}  ·  {AppText.ModeName(Rule.Mode)}";
}

public sealed partial class ServiceCenterViewModel : ReactiveObject, IDisposable
{
    private readonly Config _config = AppManager.Instance.Config;
    private readonly CoreManager _core = CoreManager.Instance;
    private readonly ServiceJournal _journal = ServiceJournal.Instance;
    private readonly CancellationTokenSource _closed = new();
    private readonly Timer _timer;
    private ServiceCard _selected;
    private IReadOnlyList<ServiceDecision> _decisions = [];
    private long _sequence = -1;
    private ServerTrial.Review? _trial;

    public ServiceCard[] Choices { get; } = ConnectionPresets.Services.Select(p => new ServiceCard(p)).ToArray();
    [Reactive] public partial IReadOnlyList<ServiceCard> Pins { get; set; } = [];
    public ServiceCard Selected
    {
        get => _selected;
        set
        {
            if (value == null || value == _selected) return;
            this.RaiseAndSetIfChanged(ref _selected, value);
            _sequence = -1;
            this.RaisePropertyChanged(nameof(SelectedPin));
            Refresh();
        }
    }

    public ServiceCard? SelectedPin
    {
        get => Pins.Contains(Selected) ? Selected : null;
        set { if (value != null) Selected = value; }
    }

    [Reactive] public partial string PinCaption { get; set; } = "";
    [Reactive] public partial string Rule { get; set; } = "";
    [Reactive] public partial string Route { get; set; } = "";
    [Reactive] public partial string CheckedAt { get; set; } = "";
    [Reactive] public partial string Page { get; set; } = "";
    [Reactive] public partial string Details { get; set; } = "";
    [Reactive] public partial string Apps { get; set; } = "";
    [Reactive] public partial string History { get; set; } = "";
    [Reactive] public partial string Error { get; set; } = "";
    [Reactive] public partial string Batch { get; set; } = "";
    [Reactive] public partial bool CanCheck { get; set; }
    [Reactive] public partial bool CanBatch { get; set; }
    [Reactive] public partial bool CanReview { get; set; } = true;
    [Reactive] public partial bool HasEndpoints { get; set; }
    [Reactive] public partial bool HasDetails { get; set; }
    [Reactive] public partial bool HasAutoRules { get; set; }
    [Reactive] public partial string AppCaption { get; set; } = "";
    [Reactive] public partial IReadOnlyList<AutoServiceRule> AutoRules { get; set; } = [];
    [Reactive] public partial IReadOnlyList<ServiceEndpointRow> Endpoints { get; set; } = [];
    [Reactive] public partial IReadOnlyList<CheckGroupViewModel> Paths { get; set; } = [];
    public int? AppNumber { get; private set; }

    public ReactiveCommand<RxVoid, RxVoid> TogglePinCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> CheckCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> CheckAllCmd { get; }

    public ServiceCenterViewModel()
    {
        _selected = Choices[0];
        TogglePinCmd = ReactiveCommand.CreateFromTask(TogglePinAsync);
        CheckCmd = ReactiveCommand.CreateFromTask(() => CheckAsync(Selected.Preset), this.WhenAnyValue(x => x.CanCheck));
        CheckAllCmd = ReactiveCommand.CreateFromTask(() => CheckAsync(null), this.WhenAnyValue(x => x.CanBatch));
        LoadPins();
        _selected = Pins.FirstOrDefault() ?? Choices[0];
        Refresh();
        _timer = new Timer(_ => RxSchedulers.MainThreadScheduler.Schedule(Refresh), null, 2000, 2000);
    }

    public void Open(string id)
    {
        if (Choices.FirstOrDefault(c => c.Preset.Id == id) is { } card) Selected = card;
    }

    private void LoadPins()
    {
        Pins = ServiceJournal.Pins(_config).Select(p => Choices.First(c => c.Preset == p)).ToArray();
        this.RaisePropertyChanged(nameof(SelectedPin));
    }

    private async Task TogglePinAsync()
    {
        Error = "";
        var old = _config.PinnedServiceIds;
        var ids = Pins.Select(c => c.Preset.Id).ToList();
        if (!ids.Remove(Selected.Preset.Id)) ids.Add(Selected.Preset.Id);
        _config.PinnedServiceIds = ids;
        if (await ConfigHandler.SaveConfig(_config) != 0)
        {
            if (_config.PinnedServiceIds == ids) _config.PinnedServiceIds = old;
            Error = AppText.ServiceSaveError;
        }
        LoadPins();
        Refresh();
    }

    internal static string RuleText(Config config, string host)
    {
        lock (ConnectionRulesManager.RulesLock)
        {
            var rule = SiteCheckManager.FindRule(config.ConnectionRules, host);
            var text = rule == null ? AppText.ServiceDefault : AppText.ModeName(rule.Mode);
            if (rule?.Mode != EConnectionMode.Block && config.ConnectionRulesOverride is { } forced)
                text += $" ({AppText.ServiceOverride} · {AppText.ModeName(forced)})";
            return text;
        }
    }

    internal static string PageStatus(ServiceStatus state) => state.Health == ServiceHealth.Working
        ? AppText.CenterPageOk : AppText.ServiceHealthName(state.Health);

    internal static string CardStatus(ServiceStatus state, string id, AppSessions.Snapshot apps)
    {
        if (state.Health is ServiceHealth.Checking or ServiceHealth.CoreOffline or ServiceHealth.Unavailable) return PageStatus(state);
        if (state.Probe?.Parts.Any(p => p.Reply.Health != ServiceHealth.Working) == true) return AppText.CenterPartial;
        if (apps.Rows.Any(row => apps.Protected.Contains(row.Number) && row.Services.Keys.Any(s => s.Id == id))) return AppText.Protected;
        if (id == "youtube")
        {
            var media = apps.Rows.SelectMany(row => row.Services).Where(s => s.Key.Id == id && s.Key.Media).ToArray();
            if (media.Length > 0) return media.Any(p => p.Value != default) ? AppText.CenterReceived : AppText.CenterWaiting;
        }
        return PageStatus(state);
    }

    private void Refresh()
    {
        if (_closed.IsCancellationRequested) return;
        var now = DateTime.Now;
        var current = _core.Progress;
        if (!_core.ChecksConnected || current?.Profile != _config.IndexId || current?.Phase != ConnectionProgress.Stage.Checking
            || _core.HasCoreDied || KillSwitchManager.Instance.IsEngaged || NetworkResumeManager.Instance.IsRecovering) current = null;
        var apps = current?.Tun == true ? _core.Apps.Read() : new AppSessions.Snapshot([], 0, []);
        var state = _journal.Read(Selected.Preset.Id, now);
        PinCaption = Pins.Contains(Selected) ? AppText.CenterUnpin : AppText.CenterPin;
        var canBatch = Pins.Count > 0;
        foreach (var card in Pins.Append(Selected).Distinct())
        {
            var status = card == Selected ? state : _journal.Read(card.Preset.Id, now);
            card.Status = CardStatus(status, card.Preset.Id, apps);
            card.Attention = status.Health is ServiceHealth.Unavailable or ServiceHealth.CoreOffline
                || card.Status == AppText.CenterPartial;
            if (status.Health == ServiceHealth.Checking) canBatch = false;
        }
        CanBatch = canBatch;
        CanCheck = state.Health != ServiceHealth.Checking;
        Batch = Pins.Count > 1 ? AppText.ServiceBatch(_journal.BatchHealth(_config, now)) : "";
        Rule = RuleText(_config, Selected.Host);
        Route = state.Route is { } mode ? $"{AppText.ModeName(mode)}  ·  {state.ConnectedAt:HH:mm:ss}" : AppText.ServiceUnknown;
        CheckedAt = state.CheckedAt?.ToString("HH:mm:ss") ?? "—";
        Page = PageStatus(state);
        if (state.CheckDuration is { } elapsed)
            Page += "  ·  " + string.Format(AppText.ServiceCheckTime, Math.Ceiling(elapsed.TotalMilliseconds));
        Details = AppText.ServiceProbeDetails(state.Probe);
        HasDetails = Details.Length > 0;
        var endpoints = state.Probe?.Parts.Select(p => new ServiceEndpointRow(AppText.CenterEndpoint(p.Endpoint),
            p.Reply is { Stage: ProbeStage.Complete or ProbeStage.HttpError, StatusCode: { } code }
                ? $"HTTP {code}" : AppText.ServiceProbeDetails(p.Reply),
            p.Reply.Health != ServiceHealth.Working)).ToArray() ?? [];
        if (!Endpoints.SequenceEqual(endpoints)) Endpoints = endpoints;
        HasEndpoints = Endpoints.Count != 0;
        UpdateApps(current, apps);
        var decisions = _journal.Decisions();
        var events = _core.Checks.Snapshot();
        var seq = events.FirstOrDefault().Sequence;
        var trial = _journal.LastTrial;
        if (seq != _sequence || !_decisions.SequenceEqual(decisions) || trial != _trial)
        {
            _decisions = decisions;
            _sequence = seq;
            _trial = trial;
            var history = CheckReport.ServiceHistory(decisions, events);
            if (trial != null)
            {
                var id = Selected.Preset.Id;
                var observed = trial.Media.Contains(id) ? AppText.QualityMedia : trial.Services.Contains(id)
                    ? AppText.QualityData : AppText.QualityNoData;
                history = $"{trial.Summary}\n{Selected.Name} · {observed}\n{history}";
            }
            History = history;
        }
        var rules = SiteAutoFixPolicy.AddedRules(_config);
        if (!AutoRules.Select(r => r.Rule).SequenceEqual(rules)) AutoRules = rules.Select(r => new AutoServiceRule(r)).ToArray();
        HasAutoRules = AutoRules.Count != 0;
    }

    private void UpdateApps(ConnectionProgress? current, AppSessions.Snapshot apps)
    {
        var id = Selected.Preset.Id;
        var rows = apps.Rows.Where(r => r.Services.Keys.Any(s => s.Id == id)).ToArray();
        AppNumber = rows.Length == 1 ? rows[0].Number : null;
        AppCaption = AppNumber == null ? AppText.SessionsTitle : AppText.CenterOpenApp;
        Apps = rows.Length switch
        {
            0 => AppText.CenterUnlinked,
            1 => $"#{rows[0].Number}  {rows[0].Name}" + (apps.Protected.Contains(rows[0].Number) ? $" · {AppText.Protected}" : ""),
            _ => AppText.CenterManyApps
        };
        var paths = (from row in rows
                     from path in current?.Groups ?? []
                     where row.HasService(id, path.Scope)
                     select (row, path)).ToArray();
        if (Paths.Count != paths.Length || Paths.Where((p, i) => p.Group != paths[i].path
            || p.AppNumber != paths[i].row.Number || p.ServiceId != id).Any())
            Paths = paths.Select(p => new CheckGroupViewModel(p.path, id)).ToArray();
        var pause = SwitchPause.Instance.Current;
        for (int i = 0; i < paths.Length; i++) Paths[i].Refresh(current != null && _core.CanCheck(current), apps, pause, paths[i].row);
        if (rows.Length > 0 && paths.Length == 0) Apps += $" · {AppText.PathUncertain}";
    }

    private async Task CheckAsync(ConnectionPreset? preset)
    {
        Error = "";
        try
        {
            var task = preset == null
                ? _journal.CheckPinnedAsync(_config, SiteCheckManager.CheckServiceAsync, _closed.Token)
                : _journal.CheckAsync(preset, SiteCheckManager.CheckServiceDetailsAsync, _closed.Token, _config);
            Refresh();
            await task;
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(ServiceCenterViewModel), ex);
            Error = AppText.ServiceCheckError;
        }
        Refresh();
    }

    public async Task ReviewAsync(AutoServiceRule row, bool keep)
    {
        if (!CanReview) return;
        CanReview = false;
        Error = "";
        try
        {
            if (!await SiteAutoFixManager.Instance.ReviewAsync(_config, row.Rule, keep)) Error = AppText.ServiceSaveError;
        }
        finally
        {
            CanReview = true;
            Refresh();
        }
    }

    public void Dispose()
    {
        _timer.Dispose();
        _closed.Cancel();
        _closed.Dispose();
    }
}
