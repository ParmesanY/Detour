namespace ServiceLib.ViewModels;

/// <summary>
/// One clear Connect / Disconnect switch on top of v2rayN's two separate controls (TUN toggle and
/// system proxy mode). "Connected" means system traffic actually goes through the core.
/// </summary>
public partial class ConnectionPanelViewModel : MyReactiveObject
{
    private readonly StatusBarViewModel _statusBar;
    private readonly Timer _engagedPoll;

    public ReactiveCommand<RxVoid, RxVoid> ToggleCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> UnblockCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> CheckIpCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> RetryServicesCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> PauseSwitchesCmd { get; }
    [Reactive] public partial string PauseCaption { get; set; } = "";
    [Reactive] public partial string SessionsCaption { get; set; } = AppText.SessionsTitle;
    public ReactiveCommand<RxVoid, RxVoid> NewBridgeCodeCmd { get; }

    [Reactive] public partial bool BrowserBridge { get; set; }
    [Reactive] public partial string BridgeCode { get; set; } = string.Empty;

    [Reactive] public partial bool AutoRun { get; set; }
    [Reactive] public partial bool ConnectOnStartup { get; set; }

    /// <summary>Warning about other VPN / bypass apps running; empty if none.</summary>
    [Reactive] public partial string ConflictText { get; set; } = string.Empty;

    [Reactive] public partial string IpCheckText { get; set; } = string.Empty;
    [Reactive] public partial bool IpCheckWarning { get; set; }

    [Reactive] public partial bool KillSwitchEnabled { get; set; }
    [Reactive] public partial bool KillSwitchEngaged { get; set; }
    [Reactive] public partial bool AutoFailover { get; set; }
    [Reactive] public partial bool GameMode { get; set; }
    [Reactive] public partial bool AntiCheatPause { get; set; }
    [Reactive] public partial bool AutoFixSites { get; set; }

    // Emergency mode (Tor)
    [Reactive] public partial bool EmergencyActive { get; set; }
    [Reactive] public partial bool EmergencyBusy { get; set; }
    [Reactive] public partial bool EmergencyOffered { get; set; }
    [Reactive] public partial bool EmergencyServerBack { get; set; }
    [Reactive] public partial string EmergencyStatus { get; set; } = string.Empty;
    [Reactive] public partial string EmergencyButtonText { get; set; } = string.Empty;
    [Reactive] public partial string EmergencyBridges { get; set; } = string.Empty;
    public ReactiveCommand<RxVoid, RxVoid> EmergencyToggleCmd { get; private set; } = null!;
    public ReactiveCommand<RxVoid, RxVoid> EmergencySaveBridgesCmd { get; private set; } = null!;
    public ReactiveCommand<RxVoid, RxVoid> EmergencyDismissCmd { get; private set; } = null!;

    private void InitEmergency()
    {
        EmergencyBridges = _config.EmergencyItem.Bridges;
        EmergencyToggleCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            var mgr = EmergencyModeManager.Instance;
            if (mgr.IsActive)
            {
                await mgr.DeactivateAsync();
                return;
            }
            var progress = new Progress<int>(p => EmergencyStatus = string.Format(AppText.EmergencyConnecting, p));
            var (_, msg) = await mgr.ActivateAsync(progress);
            NoticeManager.Instance.Enqueue(msg);
            RefreshEmergency();
        }, this.WhenAnyValue(x => x.EmergencyBusy).Select(b => !b));
        EmergencySaveBridgesCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            var lines = TorManager.ParseBridges(EmergencyBridges);
            _config.EmergencyItem.Bridges = string.Join(Environment.NewLine, lines);
            EmergencyBridges = _config.EmergencyItem.Bridges;
            await ConfigHandler.SaveConfig(_config);
            NoticeManager.Instance.Enqueue(string.Format(AppText.EmergencyBridgesSaved, lines.Count));
        });
        EmergencyDismissCmd = ReactiveCommand.Create(() => EmergencyModeManager.Instance.DismissOffer());

        EmergencyModeManager.Instance.StateChanged += () => RxSchedulers.MainThreadScheduler.Schedule(RefreshEmergency);
        TorManager.Instance.StateChanged += () => RxSchedulers.MainThreadScheduler.Schedule(RefreshEmergency);
        RefreshEmergency();
    }

    private void RefreshEmergency()
    {
        var mgr = EmergencyModeManager.Instance;
        var tor = TorManager.Instance;
        EmergencyActive = mgr.IsActive;
        EmergencyBusy = mgr.IsConnecting;
        EmergencyOffered = mgr.Offered && !mgr.IsActive;
        EmergencyServerBack = mgr.ServerBack && mgr.IsActive;
        EmergencyButtonText = mgr.IsActive ? AppText.EmergencyOff : AppText.EmergencyOn;
        EmergencyStatus = mgr.IsConnecting
            ? string.Format(AppText.EmergencyConnecting, tor.Progress)
            : mgr.IsActive
                ? string.Format(AppText.EmergencyActive, tor.BridgeKind == "user" ? AppText.EmergencyKindUser : AppText.EmergencyKindSnowflake)
                : string.Empty;
    }
    [Reactive] public partial bool ResumeReconnect { get; set; }

    /// <summary>"Game: cs2.exe — server pinned" while game mode holds the server; empty otherwise.</summary>
    [Reactive] public partial string GameText { get; set; } = string.Empty;

    /// <summary>Rules with a server list and the server each one is on now, one per line; empty without lists.</summary>
    [Reactive] public partial string RuleServersText { get; set; } = string.Empty;

    public static string FormatRuleServers(IEnumerable<RuleServerFailover.Status> lists, Func<string, string> targets)
        => string.Join("\n", lists.Select(s => s.LastDown == null
            ? string.Format(AppText.RuleServerLine, targets(s.ListText), s.Current)
            : string.Format(AppText.RuleServerLineDown, targets(s.ListText), s.Current, s.LastDown)));

    [Reactive] public partial bool IsConnected { get; set; }

    /// <summary>true: whole computer via TUN; false: only apps that honour the system proxy.</summary>
    [Reactive] public partial bool UseTun { get; set; }

    [Reactive] public partial string StatusTitle { get; set; } = string.Empty;
    [Reactive] public partial string ConnectionSteps { get; set; } = string.Empty;
    [Reactive] public partial bool ConnectionWarning { get; set; }
    [Reactive] public partial bool CanRetryServices { get; set; }
    private string _retryImpact = "";
    [Reactive] public partial string StatusDetail { get; set; } = string.Empty;
    [Reactive] public partial string ButtonText { get; set; } = string.Empty;

    // Live readouts for the connection panel.
    [Reactive] public partial string ServerName { get; set; } = "—";
    [Reactive] public partial string ModeText { get; set; } = "—";
    [Reactive] public partial string UptimeText { get; set; } = "--:--:--";
    [Reactive] public partial string DownText { get; set; } = "—";
    [Reactive] public partial string UpText { get; set; } = "—";
    [Reactive] public partial string DirectText { get; set; } = "—";

    /// <summary>Traffic that went past the VPN today (TrafficSplitManager); empty until there is any.</summary>
    [Reactive] public partial string SavingsText { get; set; } = string.Empty;
    [Reactive] public partial string SavingsDetail { get; set; } = string.Empty;

    /// <summary>Traffic and expiry of the current server's subscription, as the provider reported it.</summary>
    [Reactive] public partial string SubInfoText { get; set; } = string.Empty;
    [Reactive] public partial bool SubInfoWarning { get; set; }

    private async Task RefreshSubInfoAsync()
    {
        try
        {
            var server = _config.IndexId.IsNullOrEmpty() ? null : await AppManager.Instance.GetProfileItem(_config.IndexId);
            var sub = server?.Subid.IsNullOrEmpty() != false ? null : await AppManager.Instance.GetSubItem(server.Subid);
            var (text, warn) = FormatSubInfo(sub?.InfoUsed ?? 0, sub?.InfoTotal ?? 0, sub?.InfoExpire ?? 0, DateTime.Now);
            SubInfoText = text;
            SubInfoWarning = warn;
        }
        catch (Exception ex)
        {
            Logging.SaveLog("SubInfo", ex);
        }
    }

    /// <summary>Provider counters are bytes. Warn when ≥90% used or ≤3 days left.</summary>
    public static (string Text, bool Warning) FormatSubInfo(long used, long total, long expire, DateTime now)
    {
        var parts = new List<string>();
        var warn = false;
        used = Math.Max(0, used);
        if (total > 0)
        {
            parts.Add(string.Format(AppText.SubInfoTraffic, Utils.FormatBytes(Math.Max(0, total - used)), Utils.FormatBytes(total)));
            warn |= used >= total * 0.9;
        }
        else if (used > 0)
        {
            parts.Add(string.Format(AppText.SubInfoUsed, Utils.FormatBytes(used)));
        }
        if (expire > 0 && expire <= DateTimeOffset.MaxValue.ToUnixTimeSeconds())
        {
            var until = DateTimeOffset.FromUnixTimeSeconds(expire).LocalDateTime;
            parts.Add(string.Format(until <= now ? AppText.SubInfoExpired : AppText.SubInfoExpire, until.ToString("dd.MM.yyyy")));
            warn |= until - now <= TimeSpan.FromDays(3);
        }
        return parts.Count == 0 ? (string.Empty, false) : (AppText.SubInfoTitle + string.Join(" · ", parts), warn);
    }

    private void RefreshSavings()
    {
        var s = TrafficSplitManager.Instance.Snapshot();
        static string Size(long b) => Utils.FormatBytes(b);
        static int Percent(long part, long all) => all > 0 ? (int)Math.Round(part * 100.0 / all) : 0;

        var today = s.TodayVpn + s.TodayDirect + s.TodayZapret;
        var total = s.TotalVpn + s.TotalDirect + s.TotalZapret;
        if (total <= 0)
        {
            SavingsText = SavingsDetail = string.Empty;
            return;
        }
        var todayPast = s.TodayDirect + s.TodayZapret;
        var totalPast = s.TotalDirect + s.TotalZapret;
        SavingsText = string.Format(AppText.SavingsToday, Size(todayPast), Size(today), Percent(todayPast, today));
        SavingsDetail = string.Format(AppText.SavingsDetail, Size(s.TodayZapret), Size(s.TodayDirect), Size(s.TodayVpn),
            s.Since?.ToString("dd.MM.yyyy") ?? "—", Size(totalPast), Percent(totalPast, total));
    }

    /// <summary>Last <see cref="HistoryLength" /> per-second samples (bytes/s), newest last, for the graph.</summary>
    [Reactive] public partial double[] DownHistory { get; set; } = new double[HistoryLength];
    [Reactive] public partial double[] UpHistory { get; set; } = new double[HistoryLength];

    public const int HistoryLength = 90;
    private DateTime? _connectedSince;
    private string? _shownIndexId;

    public ConnectionPanelViewModel(StatusBarViewModel statusBar)
    {
        _config = AppManager.Instance.Config;
        _statusBar = statusBar;
        UseTun = _config.UiItem.PreferTunConnect ?? true;

        ToggleCmd = ReactiveCommand.CreateFromTask(ToggleAsync);
        UnblockCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            // Unblocking means the user accepts going without VPN: disconnect too, or it re-engages.
            await ApplyAsync(false);
            await KillSwitchManager.Instance.ReleaseAsync();
            KillSwitchEngaged = false;
        });

        CheckIpCmd = ReactiveCommand.CreateFromTask(CheckIpAsync);
        PauseSwitchesCmd = ReactiveCommand.Create(() =>
        {
            SwitchPause.Instance.Toggle();
            RefreshProgress();
        });
        RetryServicesCmd = ReactiveCommand.Create(() =>
        {
            if (IsConnected && _retryImpact == RetryImpact(CoreManager.Instance)) CoreManager.Instance.RequestCheck();
            RefreshProgress();
        });
        NewBridgeCodeCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            // A leaked code is useless once replaced: the extension has to be paired again.
            _config.BrowserBridge.Token = BrowserBridgeManager.NewToken();
            await ConfigHandler.SaveConfig(_config);
            BridgeCode = BridgeCodeText();
        });

        KillSwitchEnabled = _config.KillSwitchEnabled;
        this.WhenAnyValue(x => x.KillSwitchEnabled).Skip(1).SubscribeAsync(async v =>
        {
            _config.KillSwitchEnabled = v;
            await ConfigHandler.SaveConfig(_config);
        });
        AutoFailover = _config.AutoFailover;
        this.WhenAnyValue(x => x.AutoFailover).Skip(1).SubscribeAsync(async v =>
        {
            _config.AutoFailover = v;
            FailoverManager.Instance.NotifyReloaded();
            await ConfigHandler.SaveConfig(_config);
        });
        InitEmergency();
        AutoFixSites = _config.AutoFixSites != false;
        this.WhenAnyValue(x => x.AutoFixSites).Skip(1).SubscribeAsync(async v =>
        {
            _config.AutoFixSites = v;
            await ConfigHandler.SaveConfig(_config);
        });
        GameMode = _config.GameMode != false;
        this.WhenAnyValue(x => x.GameMode).Skip(1).SubscribeAsync(async v =>
        {
            _config.GameMode = v;
            GameModeManager.Instance.RefreshPause();
            UpdateGameText();
            await ConfigHandler.SaveConfig(_config);
        });
        ResumeReconnect = _config.ResumeReconnect != false;
        this.WhenAnyValue(x => x.ResumeReconnect).Skip(1).SubscribeAsync(async v =>
        {
            _config.ResumeReconnect = v;
            await ConfigHandler.SaveConfig(_config);
        });
        RuleServerFailover.Instance.StateChanged += () =>
        {
            var text = FormatRuleServers(RuleServerFailover.Instance.Snapshot(), RuleServerFailover.RuleTargets);
            RxSchedulers.MainThreadScheduler.Schedule(() => RuleServersText = text);
        };
        BrowserBridge = _config.BrowserBridge?.Enabled == true;
        BridgeCode = BridgeCodeText();
        this.WhenAnyValue(x => x.BrowserBridge).Skip(1).SubscribeAsync(async v =>
        {
            _config.BrowserBridge ??= new();
            _config.BrowserBridge.Enabled = v;
            BrowserBridgeManager.Instance.Apply(_config);
            await ConfigHandler.SaveConfig(_config);
            BridgeCode = BridgeCodeText();
        });
        AntiCheatPause = _config.AntiCheatPause == true;
        this.WhenAnyValue(x => x.AntiCheatPause).Skip(1).SubscribeAsync(async v =>
        {
            _config.AntiCheatPause = v;
            await ConfigHandler.SaveConfig(_config);
        });
        GameModeManager.Instance.StateChanged += _ => RxSchedulers.MainThreadScheduler.Schedule(UpdateGameText);
        AntiCheatGuard.Instance.StateChanged += _ => RxSchedulers.MainThreadScheduler.Schedule(UpdateGameText);
        var ticks = 0;
        _engagedPoll = new Timer(_ =>
        {
            var engaged = KillSwitchManager.Instance.IsEngaged;
            if (KillSwitchEngaged != engaged)
            {
                KillSwitchEngaged = engaged;
                CoreManager.Instance.RefreshCheckPolicy();
            }
            RxSchedulers.MainThreadScheduler.Schedule(RefreshProgress);
            UptimeText = _connectedSince is { } since ? FormatUptime(DateTime.Now - since) : "--:--:--";
            // The selected server can change without any status bar event reaching us.
            if (_config.IndexId != _shownIndexId)
            {
                _shownIndexId = _config.IndexId;
                Refresh();
            }
            if (ticks % 5 == 0)
            {
                RefreshSavings();
            }
            if (ticks % 30 == 0)
            {
                _ = RefreshSubInfoAsync();
            }
            // Other VPN apps: checked every ~10 s (process scan is not free).
            if (ticks++ % 10 == 0)
            {
                RefreshConflicts();
            }
        }, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));

        AppEvents.DispatcherStatisticsRequested
            .AsObservable()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(OnStatistics);

        AutoRun = _config.GuiItem.AutoRun;
        this.WhenAnyValue(x => x.AutoRun).Skip(1).SubscribeAsync(async v =>
        {
            _config.GuiItem.AutoRun = v;
            await ConfigHandler.SaveConfig(_config);
            await AutoStartupHandler.UpdateTask(_config);
        });
        ConnectOnStartup = _config.UiItem.ConnectOnStartup ?? true;
        this.WhenAnyValue(x => x.ConnectOnStartup).Skip(1).SubscribeAsync(async v =>
        {
            _config.UiItem.ConnectOnStartup = v;
            await ConfigHandler.SaveConfig(_config);
        });

        _statusBar.WhenAnyValue(x => x.EnableTun, x => x.SystemProxySelected, x => x.RunningServerDisplay, x => x.SelectedServer)
            .Subscribe(_ =>
            {
                CoreManager.Instance.SetChecksConnected(_statusBar.EnableTun || ProxyOn(_statusBar.SystemProxySelected));
                Refresh();
            });
        this.WhenAnyValue(x => x.UseTun).Skip(1).SubscribeAsync(async v =>
        {
            _config.UiItem.PreferTunConnect = v;
            await ConfigHandler.SaveConfig(_config);
            if (IsConnected)
            {
                // Switch the running connection to the other mode.
                await ApplyAsync(true);
            }
        });
        Refresh();
    }

    private static bool ProxyOn(int selected) =>
        selected is (int)ESysProxyType.ForcedChange or (int)ESysProxyType.Pac;

    /// <summary>
    /// The active server comes from the config, not from the status bar's server list: that list is
    /// left empty when there are more servers than fit in the tray menu.
    /// </summary>
    private string? _serverName;

    private async Task RefreshServerNameAsync()
    {
        var id = _config.IndexId;
        var profile = id.IsNullOrEmpty() ? null : await AppManager.Instance.GetProfileItem(id);
        if (id != _config.IndexId) return;
        _serverName = profile == null ? null : ServerNameFormatter.Split(profile.Remarks).Name;
    }

    private void Refresh()
    {
        _ = RefreshAndShowAsync();
    }

    private async Task RefreshAndShowAsync()
    {
        await RefreshServerNameAsync();
        Show();
    }

    private void Show()
    {
        IsConnected = _statusBar.EnableTun || ProxyOn(_statusBar.SystemProxySelected);
        var server = _serverName;
        var noServer = server.IsNullOrEmpty();

        if (IsConnected)
        {
            _connectedSince ??= DateTime.Now;
        }
        else
        {
            _connectedSince = null;
            DownText = UpText = DirectText = "—";
        }
        ServerName = noServer ? "—" : server!;
        ModeText = !IsConnected ? AppText.ConnModeOff : _statusBar.EnableTun ? "TUN" : "PROXY";

        RefreshProgress();
        StatusDetail = noServer
            ? AppText.ConnNoServer
            : IsConnected
                ? string.Format(_statusBar.EnableTun ? AppText.ConnViaTun : AppText.ConnViaProxy, server)
                : string.Format(AppText.ConnSelected, server);
        ButtonText = (IsConnected ? AppText.ConnDisconnect : AppText.ConnConnect).ToUpperInvariant();
    }

    private static string RetryImpact(CoreManager core)
    {
        if (core.Progress is not { Tun: true } progress || !core.CanCheck(progress)) return "";
        var scopes = progress.Groups.Where(g => g.CanRetry).Select(g => g.Scope).ToArray();
        return scopes.Length == 0 ? "" : CheckGroupViewModel.Affected(core.Apps.Read(), SwitchPause.Instance.Current, scopes);
    }

    private void RefreshProgress()
    {
        PauseCaption = SwitchPause.Instance.Caption;
        var count = SwitchPause.Instance.Current.Apps.Length;
        SessionsCaption = count == 0 ? AppText.SessionsTitle : $"{AppText.SessionsTitle} · {string.Format(AppText.ProtectedCount, count)}";
        var core = CoreManager.Instance;
        var state = ConnectionProgress.Read(core.Progress, _config.IndexId, IsConnected, IsConnected && core.HasCoreDied, KillSwitchEngaged);
        var network = NetworkResumeManager.Instance;
        if (IsConnected && !KillSwitchEngaged)
        {
            var detail = network.Detail;
            if (network.IsRecovering || network.MissingLink)
                state = new(AppText.PanelRecovering, detail.IsNotEmpty() ? detail : AppText.NetworkWaiting);
            else if (detail.IsNotEmpty())
                state = state with { Detail = $"{detail}{Environment.NewLine}{state.Detail}" };
        }
        StatusTitle = state.Title;
        ConnectionWarning = state.Warning;
        CanRetryServices = state.CanRetry && !NetworkResumeManager.Instance.IsRecovering;
        _retryImpact = CanRetryServices ? RetryImpact(core) : "";
        ConnectionSteps = _retryImpact.Length == 0 ? state.Detail : state.Detail + Environment.NewLine + _retryImpact;
    }

    /// <summary>
    /// Asks a public "what is my IP" service the way ordinary apps would (TUN or system proxy) and
    /// warns if the visible address is Russian, i.e. traffic probably bypasses the VPN.
    /// </summary>
    private async Task CheckIpAsync()
    {
        IpCheckWarning = false;
        IpCheckText = AppText.IpChecking;
        try
        {
            using var handler = new HttpClientHandler { UseProxy = true, Proxy = WebRequest.GetSystemWebProxy() };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            var json = JsonUtils.ParseJson(await client.GetStringAsync("https://ipwho.is/"));
            var ip = json?["ip"]?.ToString();
            var country = json?["country"]?.ToString();
            var code = json?["country_code"]?.ToString();
            var isp = json?["connection"]?["isp"]?.ToString();
            if (ip.IsNullOrEmpty())
            {
                IpCheckText = AppText.IpCheckFailed;
                return;
            }
            IpCheckWarning = string.Equals(code, "RU", StringComparison.OrdinalIgnoreCase);
            IpCheckText = string.Format(IpCheckWarning ? AppText.IpCheckRussian : AppText.IpCheckResult, ip, country, isp);
        }
        catch (Exception ex)
        {
            Logging.SaveLog("CheckIp", ex);
            IpCheckText = AppText.IpCheckFailed;
        }
    }

    /// <summary>"Code for the extension: XXXX (port 10970)" while the bridge is on, else empty.</summary>
    private string BridgeCodeText() =>
        _config.BrowserBridge is { Enabled: true, Token: { Length: > 0 } token } b
            ? string.Format(AppText.BridgeCode, token, b.Port)
            : string.Empty;

    /// <summary>"Game: cs2.exe — server pinned · zapret paused: FACEIT", or empty.</summary>
    private void UpdateGameText()
    {
        var parts = new List<string>();
        if (GameModeManager.Instance.ActiveGame is { } game && _config.GameMode != false)
        {
            parts.Add(string.Format(AppText.GameModeActive, game));
        }
        if (AntiCheatGuard.Instance.Active is { } ac)
        {
            parts.Add(string.Format(AppText.AntiCheatActive, ac));
        }
        GameText = string.Join(" · ", parts);
    }

    private void OnStatistics(ServerSpeedItem update)
    {
        if (!IsConnected)
        {
            return;
        }
        DownText = FormatSpeed(update.ProxyDown);
        UpText = FormatSpeed(update.ProxyUp);
        DirectText = FormatSpeed(update.DirectDown + update.DirectUp);
        DownHistory = Push(DownHistory, update.ProxyDown + update.DirectDown);
        UpHistory = Push(UpHistory, update.ProxyUp + update.DirectUp);

        static double[] Push(double[] history, long value)
        {
            var next = new double[HistoryLength];
            Array.Copy(history, 1, next, 0, HistoryLength - 1);
            next[^1] = Math.Max(0, value);
            return next;
        }
    }

    /// <summary>"12.4 MB/s", "512 KB/s", "0 B/s".</summary>
    public static string FormatSpeed(long bytesPerSecond)
    {
        string[] units = ["B/s", "KB/s", "MB/s", "GB/s"];
        double v = Math.Max(0, bytesPerSecond);
        var i = 0;
        while (v >= 1024 && i < units.Length - 1)
        {
            v /= 1024;
            i++;
        }
        return i == 0 ? $"{v:0} {units[i]}" : v < 10 ? $"{v:0.0} {units[i]}" : $"{v:0} {units[i]}";
    }

    public static string FormatUptime(TimeSpan t)
    {
        return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
    }

    private void RefreshConflicts()
    {
        try
        {
            var conflicts = VpnConflictDetector.Detect();
            ConflictText = conflicts.Count == 0 ? string.Empty : string.Format(AppText.ConflictWarning, string.Join(", ", conflicts));
        }
        catch (Exception ex)
        {
            Logging.SaveLog("VpnConflictDetector", ex);
        }
    }

    private async Task ToggleAsync()
    {
        RefreshConflicts();
        await RefreshServerNameAsync();
        if (!IsConnected && _serverName.IsNullOrEmpty())
        {
            NoticeManager.Instance.Enqueue(AppText.ConnNoServer);
            return;
        }
        await ApplyAsync(!IsConnected);
    }

    private async Task ApplyAsync(bool connect)
    {
        if (!connect)
        {
            _statusBar.EnableTun = false;
            _statusBar.SystemProxySelected = (int)ESysProxyType.ForcedClear;
        }
        else if (UseTun)
        {
            // TUN covers every app; the system proxy would be redundant.
            _statusBar.SystemProxySelected = (int)ESysProxyType.ForcedClear;
            _statusBar.EnableTun = true;
        }
        else
        {
            _statusBar.EnableTun = false;
            _statusBar.SystemProxySelected = (int)ESysProxyType.ForcedChange;
        }
        await RefreshAndShowAsync();
    }
}
