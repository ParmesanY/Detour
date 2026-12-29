namespace ServiceLib.ViewModels;

public sealed partial class QualityChoice : ReactiveObject
{
    internal ProfileItem Profile { get; }
    internal bool Favorite { get; }
    internal string Id => Profile.IndexId;
    public string Name { get; }
    public string? Code => Scene?.Code ?? ServerNameFormatter.ExitCountry(Profile.Remarks);
    public ServerPanorama? Scene => field ??= ServerPanorama.Find(Profile.Remarks);
    public string Location
    {
        get
        {
            var protocol = ServerPanorama.Protocol(new() { ConfigType = Profile.ConfigType, StreamSecurity = Profile.StreamSecurity });
            return (Scene?.Country ?? Code) is { } country ? $"{country}  ·  {protocol}" : protocol;
        }
    }
    [Reactive] public partial bool Included { get; set; }
    [Reactive] public partial bool CanToggle { get; set; } = true;

    internal QualityChoice(ProfileItem profile, bool favorite)
    {
        Profile = profile;
        Favorite = favorite;
        Name = ServerPanorama.DisplayName(profile.Remarks, profile.ConfigType);
    }
}

public sealed record QualityRow(string Name, string Count, string Typical, string Tail, string Spread, string Download, string When);
public sealed record QualityDay(string Day, string Value, double Height, string Details);

public sealed partial class QualityViewModel : ReactiveObject, IDisposable
{
    private enum Prompt { None, Ping, Download, Measuring, Forget, Clear, Switch, Trial, Message, Waiting }
    private readonly Config _config = AppManager.Instance.Config;
    private readonly QualityHistory _history = QualityHistory.Instance;
    private readonly ProfilesViewModel _source;
    private readonly bool _historyOnly;
    private QualityChoice[] _items = [];
    private QualityChoice? _selected;
    private QualityNetwork? _network;
    private int _networkIndex, _goal;
    private bool _favorites;
    private CancellationTokenSource? _stop;
    private ServerTrial? _trial;
    private Prompt _prompt;
    private bool _closed;
    private string _ping = "", _download = "";

    public QualityViewModel(ProfilesViewModel source, bool history = false)
    {
        _source = source;
        _historyOnly = history;
        NetworkResumeManager.Instance.CheckNetworkChanged += NetworkChanged;
        HistoryOpen = history;
        Saving = _history.Saving;
    }

    [Reactive] public partial IReadOnlyList<QualityChoice> Choices { get; set; } = [];
    [Reactive] public partial IReadOnlyList<QualityRow> Rows { get; set; } = [];
    [Reactive] public partial IReadOnlyList<QualityDay> Days { get; set; } = [];
    [Reactive] public partial string Connection { get; set; } = "";
    [Reactive] public partial string Recommendation { get; set; } = "";
    [Reactive] public partial string Reason { get; set; } = "";
    [Reactive] public partial string Hint { get; set; } = "";
    [Reactive] public partial string Detail { get; set; } = "";
    [Reactive] public partial string Summary { get; set; } = "";
    [Reactive] public partial string Feedback { get; set; } = "";
    [Reactive] public partial string Filter { get; set; } = "";
    [Reactive] public partial bool CanTest { get; set; }
    [Reactive] public partial bool CanTry { get; set; }
    [Reactive] public partial bool Saving { get; set; }
    [Reactive] public partial bool HistoryOpen { get; set; }
    [Reactive] public partial bool Enabled { get; set; } = true;
    [Reactive] public partial bool DialogOpen { get; set; }
    [Reactive] public partial string Title { get; set; } = "";
    [Reactive] public partial string Message { get; set; } = "";
    [Reactive] public partial string Primary { get; set; } = "";
    [Reactive] public partial string Secondary { get; set; } = "";
    [Reactive] public partial bool HasPrimary { get; set; }
    [Reactive] public partial bool HasSecondary { get; set; }
    [Reactive] public partial string[] Networks { get; set; } = [];
    public string[] Goals { get; } = [AppText.QualityCalls, AppText.QualityGames, AppText.QualityVideo];

    public QualityChoice? Selected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            this.RaiseAndSetIfChanged(ref _selected, value);
            Refresh();
        }
    }

    public int Goal
    {
        get => _goal;
        set
        {
            if (value is < 0 or > 2 || value == _goal) return;
            this.RaiseAndSetIfChanged(ref _goal, value);
            Feedback = "";
            Refresh();
        }
    }

    public int Network
    {
        get => _networkIndex;
        set
        {
            if (value is < 0 or > 3 || _networkIndex == value) return;
            this.RaiseAndSetIfChanged(ref _networkIndex, value);
            Feedback = "";
            Refresh();
        }
    }

    private QualityChoice[] Checked => _items.Where(i => i.Included).ToArray();
    private QualityNetwork Current => Network == 0 ? _network! : _network! with { Key = _history.Key("manual:" + Network) };
    private QualityChoice? Active => _items.FirstOrDefault(i => i.Id == _config.IndexId);

    public async Task LoadAsync()
    {
        try
        {
            var active = _config.IndexId;
            var selected = _source.SelectedProfile?.IndexId;
            var stars = (_config.UiItem.FavoriteProfileIds ?? []).ToHashSet();
            var highlighted = _source.SelectedProfiles?.Select(p => p.IndexId).ToArray() ?? [];
            var ids = _source.ProfileItems.Select(p => p.IndexId).Concat(stars).Prepend(active).ToArray();
            var profiles = await AppManager.Instance.GetProfileItemsOrderedByIndexIds(ids);
            if (_closed) return;
            _items = profiles.Select(p => new QualityChoice(p, stars.Contains(p.IndexId))).ToArray();
            _ping = _config.SpeedTestItem.SpeedPingTestUrl;
            _download = _config.SpeedTestItem.SpeedTestUrl;
            _network = await Task.Run(() => QualityNetwork.Read(_history, 0));
            if (_closed) return;
            Networks = [_network.SessionOnly ? AppText.QualityAuto : AppText.QualityNow,
                AppText.QualityHome, AppText.QualityPhone, AppText.QualityWork];
            this.RaisePropertyChanged(nameof(Network));
            stars.IntersectWith(_items.Select(i => i.Id));
            _favorites = _source.FavoritesOnly;
            var include = InitialSelection(_historyOnly, selected, active, highlighted, stars, _favorites);
            foreach (var item in _items) item.Included = include.Contains(item.Id);
            ShowChoices(selected);
            if (_items.Length == 0) Feedback = AppText.QualityUnavailable;
            else if (_history.StorageError) Feedback = AppText.QualityStorage;
        }
        catch (Exception ex) { Error(ex); }
    }

    internal static HashSet<string> InitialSelection(bool history, string? selected, string? active,
        string[] highlighted, IEnumerable<string> stars, bool favoritesOnly = false)
    {
        if (!history && highlighted.Length > 1)
            return highlighted.Length > 4 ? [] : favoritesOnly ? [.. highlighted.Intersect(stars)] : [.. highlighted];
        var ids = new HashSet<string>();
        if (!string.IsNullOrEmpty(selected)) ids.Add(selected);
        if (history) return ids;
        if (favoritesOnly)
        {
            var favorites = stars.Take(5).ToArray();
            return favorites.Length <= 4 ? [.. favorites] : ids;
        }
        if (!string.IsNullOrEmpty(active)) ids.Add(active);
        foreach (var star in stars)
        {
            if (ids.Count >= 4) break;
            ids.Add(star);
        }
        return ids;
    }

    private void ShowChoices(string? id)
    {
        Filter = _favorites ? AppText.QualityAll : AppText.QualityFavorites;
        Choices = _items.Where(i => !_favorites || i.Favorite).ToArray();
        Selected = Choices.FirstOrDefault(c => c.Id == id) ?? Choices.FirstOrDefault(c => c.Included) ?? Choices.FirstOrDefault();
        Refresh();
    }

    public void Favorites()
    {
        if (!Enabled) return;
        _favorites = !_favorites;
        Feedback = "";
        if (_favorites)
        {
            var count = _items.Count(i => i.Favorite);
            foreach (var item in _items) item.Included = count <= 4 && item.Favorite;
            if (count == 0) Feedback = AppText.PanoramaNoFavorites;
        }
        ShowChoices(Selected?.Id);
    }

    public void Toggle(QualityChoice item)
    {
        if (!Enabled || !item.CanToggle) return;
        item.Included = !item.Included;
        Feedback = "";
        Selected = item;
        Refresh();
    }

    private QualityBatch[] Runs(QualityChoice item, bool download, DateTimeOffset now)
    {
        var p = item.Profile;
        var core = AppManager.Instance.GetCoreType(p, p.ConfigType);
        return _history.Read(QualityProbe.Series(_history, Current, p, core, download, download ? _download : _ping), now);
    }

    private static string Time(DateTimeOffset? at) => at?.ToLocalTime().ToString("dd.MM HH:mm") ?? "—";
    private static string Ms(int? ms) => ms > 0 ? $"{ms} {AppText.QualityMs}" : "—";
    private static string Rate(double? rate) => rate > 0 ? $"{rate:0.#} {AppText.QualitySpeedUnit}" : "—";
    private static string Count(QualityStats row) => row.Count > 0 ? $"{row.Success} / {row.Count}" : "—";

    private string ConnectionText()
    {
        var core = CoreManager.Instance;
        var live = core.ChecksConnected && core.Progress is { Phase: ConnectionProgress.Stage.Checking } p
            && p.Profile == _config.IndexId && core.StartupComplete && !core.HasCoreDied
            && !KillSwitchManager.Instance.IsEngaged && !NetworkResumeManager.Instance.IsRecovering;
        return $"{(live ? AppText.PanoramaCurrent : AppText.QualityConfigured)}  ·  {Active?.Name ?? "—"}";
    }

    private void NetworkChanged(CheckEvent? reason)
    {
        if (reason != null) RxSchedulers.MainThreadScheduler.Schedule(Refresh);
    }

    private void Refresh()
    {
        if (_network == null || _closed) return;
        var now = DateTimeOffset.UtcNow;
        Connection = ConnectionText();
        if (Current.Generation != NetworkResumeManager.Instance.NetworkGeneration)
        {
            CanTest = CanTry = false;
            Rows = [];
            Days = [];
            Recommendation = AppText.QualitySimilar;
            Summary = Detail = Hint = "";
            Reason = AppText.QualityChanged;
            return;
        }
        var chosen = Checked;
        foreach (var item in _items) item.CanToggle = item.Included || chosen.Length < 4;
        var supported = chosen.All(i => QualityProbe.Supported(i.Profile));
        CanTest = chosen.Length is >= 2 and <= 4 && supported;
        CanTry = Selected != null && Active != null && Selected != Active;
        var goal = (QualityGoal)Goal;
        var since = now - QualityStats.Fresh;
        var stats = chosen.Select(i => QualityStats.From(Runs(i, false, now).Where(b => b.At >= since),
            Runs(i, true, now).Where(b => b.At >= since))).ToArray();
        int winner = CanTest ? QualityStats.Recommend(goal, stats, now) : -1;
        Rows = chosen.Select((item, i) =>
        {
            var s = stats[i];
            return new QualityRow((winner == i ? "✓  " : "") + item.Name, Count(s), Ms(s.Typical), Ms(s.P95),
                s.Success > 0 ? $"{s.Spread} {AppText.QualityMs}" : "—", Rate(s.Mbps),
                $"{AppText.QualityLast} · {Time(s.Last)}    {AppText.QualitySpeed} · {Time(s.Downloaded)}");
        }).ToArray();
        Recommendation = chosen.Length < 2 ? AppText.QualityMark : AppText.QualitySimilar;
        Reason = !supported ? AppText.QualityUnsupported : chosen.Length < 2 ? AppText.QualityOne
            : stats.Any(r => r.Count < 20) ? AppText.QualityInsufficient
            : goal == QualityGoal.Video && stats.Any(s => s.Stable && s.Mbps is not > 0) ? AppText.QualityNeedSpeed
            : AppText.QualityHistoryOnly;
        Hint = goal switch
        {
            QualityGoal.Games => AppText.QualityGamesHint,
            QualityGoal.Video => AppText.QualityVideoHint,
            _ => AppText.QualityCallsHint
        };
        if (winner >= 0)
        {
            var s = stats[winner];
            var (label, metric) = goal switch
            {
                QualityGoal.Games => (AppText.QualityWinnerGames, $"{AppText.QualityTail} {Ms(s.P95)}"),
                QualityGoal.Video => (AppText.QualityWinnerVideo, $"{Rate(s.Mbps)} · {Time(s.Downloaded)}"),
                _ => (AppText.QualityWinnerCalls, $"{AppText.QualitySpread} {s.Spread} {AppText.QualityMs}")
            };
            Recommendation = $"{label} · {chosen[winner].Name}";
            Reason = $"{metric}  ·  {Count(s)} {AppText.QualitySuccess}";
            if (stats.Count(row => row.Stable) == 1) Reason += "  ·  " + AppText.QualityOnlyStable;
        }
        RefreshHistory(now);
    }

    private void RefreshHistory(DateTimeOffset now)
    {
        var delays = Selected == null ? [] : Runs(Selected, false, now);
        var speed = Selected == null ? [] : Runs(Selected, true, now);
        var all = QualityStats.From(delays, speed);
        int failed = 0, recovered = 0;
        bool down = false;
        DateTimeOffset? stable = null;
        foreach (var run in delays)
        {
            if (run.Replies.Contains(0)) failed++;
            if (QualityStats.From([run], []).Stable) stable = run.At;
            foreach (var reply in run.Replies)
            {
                if (down && reply != 0) recovered++;
                down = reply == 0;
            }
        }
        Summary = $"{Selected?.Name}  ·  {(Saving && !Current.SessionOnly ? AppText.QualityWeek : AppText.QualityAuto)}" +
            $"    {AppText.QualityLast} · {Time(all.Last)}    {AppText.QualitySpeed} · {Rate(all.Mbps)} ({Time(all.Downloaded)})";
        Detail = all.Count == 0 ? AppText.QualityEmpty :
            $"{AppText.QualitySuccessful} {Count(all)}    {AppText.QualityTypical} {Ms(all.Typical)}    " +
            $"{AppText.QualityTail} {Ms(all.P95)}    {AppText.QualityMisses} {all.Count - all.Success}\n" +
            $"{AppText.QualityUnstable} {failed}    {AppText.QualityRecoveries} {recovered}    {AppText.QualityLastStable} · {Time(stable)}";
        var daily = Enumerable.Range(-6, 7).Select(offset =>
        {
            var day = now.LocalDateTime.Date.AddDays(offset);
            return (day, stats: QualityStats.From(delays.Where(r => r.At.LocalDateTime.Date == day), []));
        }).ToArray();
        var max = Math.Max(1, daily.Max(d => d.stats.Typical));
        Days = daily.Select(d => new QualityDay(d.day.ToString("dd.MM"), Ms(d.stats.Typical),
            d.stats.Typical == 0 ? 1 : Math.Max(3, 42d * d.stats.Typical / max),
            $"{AppText.QualitySuccessful} {Count(d.stats)} · {AppText.QualityTail} {Ms(d.stats.P95)}")).ToArray();
    }

    private void Dialog(Prompt mode, string title = "", string message = "", string positive = "", string negative = "")
    {
        _prompt = mode;
        Title = title;
        Message = message;
        Primary = positive;
        Secondary = negative;
        HasPrimary = positive.Length > 0;
        HasSecondary = negative.Length > 0;
        DialogOpen = mode != Prompt.None;
        Enabled = !DialogOpen;
    }

    private void Error(Exception ex)
    {
        Logging.SaveLog($"Quality: {ex.GetType().Name}");
        Dialog(Prompt.Message, AppText.QualityTitle, AppText.QualityFailed, AppText.QualityDone);
    }

    public void ConfirmTest(bool download)
    {
        if (!Enabled || !CanTest) return;
        var list = Checked;
        var url = download ? _download : _ping;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) { Feedback = AppText.QualityFailed; return; }
        var cost = download ? string.Format(AppText.QualityDownloadCost, list.Length)
            : string.Format(AppText.QualityTestCost, QualityStats.Attempts);
        Dialog(download ? Prompt.Download : Prompt.Ping, download ? AppText.QualityDownload : AppText.QualityCheck,
            $"{string.Join("  ·  ", list.Select(i => i.Name))}\n{AppText.QualityProbeTarget} · {uri.Host}\n\n{cost}",
            AppText.QualityStart, AppText.Cancel);
    }

    private async Task<bool> IsSameAsync(QualityNetwork network, ProfileItem[] profiles)
    {
        if (!network.Unchanged || _config.SpeedTestItem.SpeedTestUrl != _download
            || _config.SpeedTestItem.SpeedPingTestUrl != _ping) return false;
        var current = await AppManager.Instance.GetProfileItemsByIndexIdsAsMap(profiles.Select(p => p.IndexId));
        return profiles.All(p => current.TryGetValue(p.IndexId, out var entry)
            && JsonUtils.Serialize(entry, false) == JsonUtils.Serialize(p, false))
            && network == await Task.Run(() => QualityNetwork.Read(_history, Network));
    }

    private async Task MeasureAsync(bool download)
    {
        var network = Current;
        var profiles = Checked.Select(i => i.Profile).ToArray();
        using var stop = new CancellationTokenSource();
        _stop = stop;
        int total = profiles.Length * (download ? 1 : QualityStats.Attempts);
        var names = string.Join("  ·  ", profiles.Select(p => ServerPanorama.DisplayName(p.Remarks, p.ConfigType)));
        Dialog(Prompt.Measuring, AppText.QualityTesting, names, negative: AppText.QualityStop);
        var progress = new Progress<int>(n =>
        {
            if (_stop == stop) Message = $"{names}\n\n{n} / {total}";
        });
        try
        {
            if (!await IsSameAsync(network, profiles)) { Feedback = AppText.QualityChanged; return; }
            var runs = await Task.Run(() => QualityProbe.RunAsync(_history, network, profiles,
                download ? _download : _ping, download, progress, stop.Token), stop.Token);
            if (!await IsSameAsync(network, profiles)) { Feedback = AppText.QualityChanged; return; }
            stop.Token.ThrowIfCancellationRequested();
            if (runs.Length == 0) { Feedback = AppText.QualityInconclusive; return; }
            _history.Record(runs);
            Feedback = _history.StorageError ? AppText.QualityStorage : $"{AppText.QualityComplete} · {Time(runs.Last().At)}";
            Refresh();
        }
        catch (OperationCanceledException) { Feedback = stop.IsCancellationRequested ? AppText.QualityStopped : AppText.QualityChanged; }
        finally
        {
            _stop = null;
            Dialog(Prompt.None);
        }
    }

    public async Task SetSavingAsync(bool save)
    {
        if (!Enabled || Saving == save) return;
        try
        {
            var ok = _history.SetSaving(save);
            Saving = _config.UiItem.SaveQualityHistory = _history.Saving;
            var saved = await ConfigHandler.SaveConfig(_config);
            if (saved != 0 && save)
            {
                _history.SetSaving(false);
                Saving = _config.UiItem.SaveQualityHistory = false;
            }
            Feedback = ok && saved == 0 ? "" : AppText.QualityStorage;
            Refresh();
        }
        catch (Exception ex) { Error(ex); }
    }

    public void ConfirmClear(bool all)
    {
        if (_network == null || !Enabled) return;
        Dialog(all ? Prompt.Clear : Prompt.Forget, all ? AppText.QualityClearAll : AppText.QualityClearNetwork,
            all ? AppText.QualityClearEvery : AppText.QualityClearPrompt, AppText.QualityErase, AppText.Cancel);
    }

    private static string Explanation(ServerTrial.Block reason) => reason switch
    {
        ServerTrial.Block.Offline => AppText.QualityOffline,
        ServerTrial.Block.Protected => AppText.QualityProtected,
        ServerTrial.Block.Route => AppText.QualityRoute,
        ServerTrial.Block.Missing => AppText.QualityMissing,
        ServerTrial.Block.Changed => AppText.QualityChanged,
        ServerTrial.Block.Unanswered => AppText.QualityUnanswered,
        ServerTrial.Block.Storage => AppText.QualitySaveFailed,
        ServerTrial.Block.Target => AppText.QualityHttps,
        ServerTrial.Block.Pinned => AppText.QualityPinUnknown,
        _ => ""
    };

    internal static string Impact(Config config, AppSessions.Snapshot apps)
    {
        var lines = new List<string>();
        foreach (var group in apps.Rows.GroupBy(r => r.Route.Uncertain ? AppText.QualityUnknown :
                     r.Route.Affects(CheckScope.Combined) ? AppText.QualityMain : AppText.QualitySeparate))
            lines.Add($"{group.Key} · {string.Join(", ", group.Select(r => r.Name))}");
        if (apps.Unknown > 0) lines.Add(string.Format(AppText.SessionsUnknown, apps.Unknown));
        if (lines.Count == 0) lines.Add(AppText.QualityNoApps);
        lock (ConnectionRulesManager.RulesLock)
        {
            foreach (var service in ServiceJournal.Pins(config))
            {
                var rule = SiteCheckManager.FindRule(config.ConnectionRules, SiteCheckManager.ServiceProbeHost(service));
                var mode = rule?.Mode == EConnectionMode.Block ? EConnectionMode.Block
                    : config.ConnectionRulesOverride ?? rule?.Mode;
                var route = mode switch
                {
                    null => AppText.ServiceDefault,
                    EConnectionMode.Vpn when !string.IsNullOrWhiteSpace(rule?.Server) => AppText.QualitySeparate,
                    EConnectionMode.Vpn => AppText.QualityMain,
                    _ => AppText.ModeName(mode.Value)
                };
                lines.Add($"{service.Name} · {AppText.QualityRule} · {route}");
            }
        }
        return string.Join(Environment.NewLine, lines);
    }

    public async Task PreviewTrialAsync()
    {
        if (!Enabled || !CanTry || Active == null || Selected == null || _source.TrialReload == null) return;
        Dialog(Prompt.Waiting, AppText.QualityTrial);
        try
        {
            var first = Active;
            var second = Selected;
            if (_config.TunModeItem.EnableTun && CoreManager.Instance.ChecksConnected)
                await StallWatchManager.Instance.RecheckAsync(default);
            if (first != Active || !await IsSameAsync(Current, [first.Profile, second.Profile]) || first != Active)
            {
                Dialog(Prompt.Message, AppText.QualityTrial, AppText.QualityChanged, AppText.QualityDone);
                Refresh();
                return;
            }
            _trial = new(_config, first.Profile, second.Profile, _source.TrialReload);
            if (_trial.Reason == ServerTrial.Block.None) await _trial.CheckPinsAsync();
            var impact = Impact(_config, _trial.BeforeApps);
            var path = $"{first.Name}  →  {second.Name}\n\n{impact}\n\n";
            if (Uri.TryCreate(_ping, UriKind.Absolute, out var uri)) path += $"{AppText.QualityProbeTarget} · {uri.Host}\n";
            if (_trial.Reason != ServerTrial.Block.None)
                Dialog(Prompt.Message, AppText.QualityTrial, path + Explanation(_trial.Reason), AppText.QualityDone);
            else Dialog(Prompt.Switch, AppText.QualityTrial, path + AppText.QualityTrialWarn, AppText.QualityStart, AppText.Cancel);
        }
        catch (Exception ex) { Error(ex); }
    }

    private static string Observed(ServerTrial trial)
    {
        var data = trial.Received.Count == 0 ? AppText.QualityNoData : string.Join(", ", trial.Received.Order());
        var services = ConnectionPresets.Services.Where(p => trial.Services.Contains(p.Id))
            .Select(p => trial.Media.Contains(p.Id) ? $"{p.Name} · {AppText.QualityMedia}" : p.Name);
        return $"{AppText.QualityData} · {data}\n{string.Join(", ", services)}";
    }

    private async Task ShowTrialAsync()
    {
        if (_trial is not { } trial || trial.Busy) return;
        var title = trial.Status switch
        {
            ServerTrial.Phase.Running => string.Format(AppText.QualityRunning, trial.Seconds),
            ServerTrial.Phase.Unconfirmed => AppText.QualityUnconfirmed,
            ServerTrial.Phase.Returned => AppText.QualityReturned,
            ServerTrial.Phase.Kept => AppText.QualityKept,
            ServerTrial.Phase.ReturnFailed => AppText.QualityNoReturn,
            _ => AppText.QualityAborted
        };
        Connection = ConnectionText();
        var replies = $"{AppText.QualityBefore} · {Ms(trial.Before)}     {AppText.QualityAfter} · {Ms(trial.After)}";
        if (trial.Back.HasValue) replies += $"     {AppText.QualityRollback} · {Ms(trial.Back)}";
        var previous = string.Join(", ", trial.BeforeApps.Rows.Where(row => row.Services.Values.Any(t => t != default))
            .Select(row => row.Name));
        var report = $"{trial.Original}  →  {trial.Candidate}\n{Connection}\n{Explanation(trial.Reason)}\n" +
            $"{AppText.QualityReplies}\n{replies}\n\n{AppText.QualityBefore} · {AppText.QualityData} · " +
            $"{(previous.Length == 0 ? AppText.QualityNoData : previous)}\n{AppText.QualityAfter} · {Observed(trial)}";
        if (trial.Pending)
        {
            bool running = trial.Status == ServerTrial.Phase.Running;
            Dialog(Prompt.Trial, title, report, running ? AppText.QualityKeep : AppText.QualityBack,
                running ? AppText.QualityBack : AppText.QualityDismiss);
            return;
        }
        var summary = $"{DateTime.Now:HH:mm} · {AppText.QualityTrialReport} · {title}\n{replies}";
        ServiceJournal.Instance.LastTrial = new(summary, [.. trial.Services], [.. trial.Media]);
        _trial = null;
        _network = await Task.Run(() => QualityNetwork.Read(_history, 0));
        Refresh();
        Dialog(Prompt.Message, title, report, AppText.QualityDone);
    }

    private async Task RunTrialAsync(ServerTrial trial)
    {
        Dialog(Prompt.Waiting, AppText.QualitySwitching);
        await trial.StartAsync();
        await ShowTrialAsync();
        while (!_closed && _trial == trial && trial.Pending)
        {
            await Task.Delay(500);
            if (_closed || _trial != trial || !trial.Pending) break;
            if (trial.Status == ServerTrial.Phase.Running && trial.Seconds == 0)
                Dialog(Prompt.Waiting, AppText.QualityReturning);
            await trial.TickAsync();
            if (_trial == trial) await ShowTrialAsync();
        }
    }

    public async Task AnswerAsync(bool positive)
    {
        try
        {
            if (_prompt == Prompt.Waiting) return;
            if (_prompt == Prompt.Measuring) { _stop?.Cancel(); return; }
            if (_prompt == Prompt.Trial && _trial is { } trial)
            {
                if (!trial.Pending) return;
                bool keep = positive == (trial.Status == ServerTrial.Phase.Running);
                Dialog(Prompt.Waiting, keep ? AppText.QualityTrial : AppText.QualityReturning);
                await trial.FinishAsync(keep);
                await ShowTrialAsync();
                return;
            }
            if (positive)
            {
                if (_prompt is Prompt.Ping or Prompt.Download) { await MeasureAsync(_prompt == Prompt.Download); return; }
                if (_prompt == Prompt.Switch && _trial != null) { await RunTrialAsync(_trial); return; }
                if (_prompt is Prompt.Forget or Prompt.Clear)
                {
                    _history.Clear(_prompt == Prompt.Clear ? null : Current.Key);
                    Feedback = _history.StorageError ? AppText.QualityStorage : "";
                    Refresh();
                }
            }
            _trial = null;
            Dialog(Prompt.None);
        }
        catch (Exception ex) { Error(ex); }
    }

    public bool CanClose()
    {
        if (!DialogOpen) return true;
        if (_prompt is not (Prompt.Waiting or Prompt.Trial)) _ = AnswerAsync(false);
        return false;
    }

    public void Dispose()
    {
        NetworkResumeManager.Instance.CheckNetworkChanged -= NetworkChanged;
        _closed = true;
        _stop?.Cancel();
    }
}
