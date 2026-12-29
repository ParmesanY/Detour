namespace ServiceLib.ViewModels;

public partial class MainWindowViewModel : MyReactiveObject
{
    public Interaction<RxVoid, string?> ReadTextFromClipboardInteraction { get; } = new();
    public Interaction<RxVoid, byte[]?> ScanScreenInteraction { get; } = new();
    public Interaction<RxVoid, string?> BrowseImageFileInteraction { get; } = new();
    public Interaction<bool?, RxVoid> ShowHideWindowInteraction { get; } = new();

    /// <summary>Asks the user for a text (input: (prompt, initial value)); null = cancelled.</summary>
    public Interaction<(string Prompt, string Initial), string?> AskTextInteraction { get; } = new();

    /// <summary>Asks for a yes/no confirmation.</summary>
    public Interaction<string, bool> ConfirmInteraction { get; } = new();

    public ReactiveCommand<RxVoid, RxVoid> NewGroupCmd { get; private set; }
    public ReactiveCommand<RxVoid, RxVoid> RenameGroupCmd { get; private set; }
    public ReactiveCommand<RxVoid, RxVoid> DeleteGroupCmd { get; private set; }

    private void InitGroupCommands()
    {
        NewGroupCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            var name = await AskTextInteraction.HandleSafe((AppText.GroupNewPrompt, string.Empty));
            if (name.IsNullOrEmpty())
            {
                return;
            }
            await ConfigHandler.AddSubItem(_config, new SubItem { Id = string.Empty, Remarks = name!.Trim(), Url = string.Empty });
            await RefreshSubscriptions();
        });

        RenameGroupCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            var sub = await CurrentGroupAsync();
            if (sub == null)
            {
                return;
            }
            var name = await AskTextInteraction.HandleSafe((AppText.GroupRenamePrompt, sub.Remarks));
            if (name.IsNullOrEmpty() || name == sub.Remarks)
            {
                return;
            }
            sub.Remarks = name!.Trim();
            await ConfigHandler.AddSubItem(_config, sub);
            await RefreshSubscriptions();
        });

        DeleteGroupCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            var sub = await CurrentGroupAsync();
            if (sub == null)
            {
                return;
            }
            var count = (await AppManager.Instance.ProfileItems(sub.Id))?.Count ?? 0;
            if (!await ConfirmInteraction.HandleSafe(string.Format(AppText.GroupDeleteConfirm, sub.Remarks, count)))
            {
                return;
            }
            await ConfigHandler.DeleteSubItem(_config, sub.Id);
            await RefreshSubscriptions();
            await RefreshServersDispatcherAsync();
        });
    }

    /// <summary>The group selected in the server list filter; null (with a notice) for "All".</summary>
    private async Task<SubItem?> CurrentGroupAsync()
    {
        var sub = _config.SubIndexId.IsNullOrEmpty() ? null : await AppManager.Instance.GetSubItem(_config.SubIndexId);
        if (sub == null)
        {
            NoticeManager.Instance.Enqueue(AppText.GroupSelectFirst);
        }
        return sub;
    }

    public bool DesignMode { get; set; }

    public ProfilesViewModel ProfilesViewModel { get; } = new();
    public MsgViewModel MsgViewModel { get; } = new();
    public ClashProxiesViewModel ClashProxiesViewModel { get; } = new();
    public ClashConnectionsViewModel ClashConnectionsViewModel { get; } = new();
    public CheckUpdateViewModel CheckUpdateViewModel { get; } = new();
    public BackupAndRestoreViewModel BackupAndRestoreViewModel { get; } = new();
    public StatusBarViewModel StatusBarViewModel { get; } = StatusBarViewModel.Instance;

    #region Menu

    //servers
    public ReactiveCommand<RxVoid, RxVoid> AddVmessServerCmd { get; }

    public ReactiveCommand<RxVoid, RxVoid> AddVlessServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> AddShadowsocksServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> AddSocksServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> AddHttpServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> AddTrojanServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> AddHysteria2ServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> AddTuicServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> AddWireguardServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> AddAnytlsServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> AddNaiveServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> AddMasqueServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> AddCustomServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> AddCustomOutboundServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> AddPolicyGroupServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> AddProxyChainServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> AddServerViaClipboardCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> AddServerViaScanCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> AddServerViaImageCmd { get; }

    //Subscription
    public ReactiveCommand<RxVoid, RxVoid> SubSettingCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SubUndoCmd { get; }

    public ReactiveCommand<RxVoid, RxVoid> SubUpdateCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SubUpdateViaProxyCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SubGroupUpdateCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SubGroupUpdateViaProxyCmd { get; }

    //Setting
    public ReactiveCommand<RxVoid, RxVoid> OptionSettingCmd { get; }

    public ReactiveCommand<RxVoid, RxVoid> RoutingSettingCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> DNSSettingCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> FullConfigTemplateCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> GlobalHotkeySettingCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> RebootAsAdminCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ClearServerStatisticsCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> OpenTheFileLocationCmd { get; }

    //Presets
    public ReactiveCommand<RxVoid, RxVoid> RegionalPresetDefaultCmd { get; }

    public ReactiveCommand<RxVoid, RxVoid> RegionalPresetRussiaCmd { get; }

    public ReactiveCommand<RxVoid, RxVoid> RegionalPresetIranCmd { get; }

    public ReactiveCommand<RxVoid, RxVoid> ReloadCmd { get; }

    [Reactive]
    public partial bool BlReloadEnabled { get; set; }

    [Reactive]
    public partial bool ShowClashUI { get; set; }

    [Reactive]
    public partial int TabMainSelectedIndex { get; set; }

    [Reactive] public partial bool BlIsWindows { get; set; }

    [Reactive] public partial bool BlNewUpdate { get; set; }

    [Reactive] public partial EGirdOrientation MainGirdOrientation { get; set; }

    #endregion Menu

    #region Init

    public MainWindowViewModel()
    {
        _config = AppManager.Instance.Config;
        ProfilesViewModel.TrialReload = ReloadTrialAsync;
        _reloadBatch = new(TimeSpan.FromMilliseconds(350), guard =>
            Signal.FromAsync(() => Reload(guard)).SubscribeOn(RxSchedulers.MainThreadScheduler).ToTask());
        BlIsWindows = Utils.IsWindows();
        MainGirdOrientation = _config.UiItem.MainGirdOrientation;

        #region WhenAnyValue && ReactiveCommand

        //servers
        AddVmessServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AddServerAsync(EConfigType.VMess);
        });
        AddVlessServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AddServerAsync(EConfigType.VLESS);
        });
        AddShadowsocksServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AddServerAsync(EConfigType.Shadowsocks);
        });
        AddSocksServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AddServerAsync(EConfigType.SOCKS);
        });
        AddHttpServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AddServerAsync(EConfigType.HTTP);
        });
        AddTrojanServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AddServerAsync(EConfigType.Trojan);
        });
        AddHysteria2ServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AddServerAsync(EConfigType.Hysteria2);
        });
        AddTuicServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AddServerAsync(EConfigType.TUIC);
        });
        AddWireguardServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AddServerAsync(EConfigType.WireGuard);
        });
        AddAnytlsServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AddServerAsync(EConfigType.Anytls);
        });
        AddNaiveServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AddServerAsync(EConfigType.Naive);
        });
        AddMasqueServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AddServerAsync(EConfigType.MASQUE);
        });
        AddCustomServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AddServerAsync(EConfigType.Custom);
        });
        AddCustomOutboundServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AddServerAsync(EConfigType.Outbound);
        });
        AddPolicyGroupServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AddServerAsync(EConfigType.PolicyGroup);
        });
        AddProxyChainServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AddServerAsync(EConfigType.ProxyChain);
        });
        AddServerViaClipboardCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AddServerViaClipboardAsync(null);
        });
        AddServerViaScanCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AddServerViaScanAsync();
        });
        AddServerViaImageCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AddServerViaImageAsync();
        });

        //Subscription
        SubSettingCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await SubSettingAsync();
        });

        InitGroupCommands();
        SubUndoCmd = ReactiveCommand.CreateFromTask(UndoSubscriptionAsync);
        SubUpdateCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await UpdateSubscriptionProcess("", false);
        });
        SubUpdateViaProxyCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await UpdateSubscriptionProcess("", true);
        });
        SubGroupUpdateCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await UpdateSubscriptionProcess(_config.SubIndexId, false);
        });
        SubGroupUpdateViaProxyCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await UpdateSubscriptionProcess(_config.SubIndexId, true);
        });

        //Setting
        OptionSettingCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await OptionSettingAsync();
        });
        RoutingSettingCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await RoutingSettingAsync();
        });
        DNSSettingCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await DNSSettingAsync();
        });
        FullConfigTemplateCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await FullConfigTemplateAsync();
        });
        GlobalHotkeySettingCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            var globalHotkeySettingViewModel = new GlobalHotkeySettingViewModel();
            if (await AppManager.Instance.WindowDialog.ShowDialogAsync(globalHotkeySettingViewModel) == true)
            {
                NoticeManager.Instance.Enqueue(ResUI.OperationSuccess);
            }
        });
        RebootAsAdminCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AppManager.Instance.RebootAsAdmin();
        });
        ClearServerStatisticsCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ClearServerStatistics();
        });
        OpenTheFileLocationCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await OpenTheFileLocation();
        });

        ReloadCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await Reload();
        });

        RegionalPresetDefaultCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ApplyRegionalPreset(EPresetType.Default);
        });

        RegionalPresetRussiaCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ApplyRegionalPreset(EPresetType.Russia);
        });

        RegionalPresetIranCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ApplyRegionalPreset(EPresetType.Iran);
        });

        #endregion WhenAnyValue && ReactiveCommand

        #region AppEvents

        AppEvents.AddServerViaClipboardRequested
            .AsObservable()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .SubscribeAsync(async _ => await AddServerViaClipboardAsync(null));

        AppEvents.HasUpdateNotified
            .AsObservable()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(bl => BlNewUpdate = bl);

        #endregion AppEvents

        ProfilesViewModel.RefreshServersRequested
            .AsObservable()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .SubscribeAsync(async _ => await RefreshServersDispatcherAsync());

        var vmReloadRequestedList = new List<IObservable<RxVoid>>
        {
            ProfilesViewModel.ReloadRequested.AsObservable(),
            StatusBarViewModel.ReloadRequested.AsObservable(),
            CheckUpdateViewModel.ReloadRequested.AsObservable(),
        };

        foreach (var reloadRequested in vmReloadRequestedList)
        {
            reloadRequested
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .SubscribeAsync(async _ => await Reload());
        }

        // Background managers (Watchdog, SiteAutoFix, Zapret, WARP) can publish CoreReloadRequested in quick bursts;
        // coalesce rapid signals within 350 ms into a single Reload so we don't tear down TUN back-to-back.
        AppEvents.CoreReloadRequested.AsObservable()
            .Subscribe(_ => { _reloadBatch.RequestAsync(); });

        StatusBarViewModel.AddServerViaScanRequested
            .AsObservable()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .SubscribeAsync(async _ => await AddServerViaScanAsync());

        StatusBarViewModel.AddServerViaClipboardRequested
            .AsObservable()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .SubscribeAsync(async _ => await AddServerViaClipboardAsync(null));

        StatusBarViewModel.ShowHideWindowRequested
            .AsObservable()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .SubscribeAsync(async blShow =>
            {
                await ShowHideWindowInteraction.HandleSafe(blShow);
            });

        StatusBarViewModel.SetDefaultServerRequested
            .AsObservable()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .SubscribeAsync(async indexId => await ProfilesViewModel.SetDefaultServer(indexId));

        StatusBarViewModel.SubscriptionsUpdateRequested
            .AsObservable()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .SubscribeAsync(async blProxy => await UpdateSubscriptionProcess("", blProxy));

        _ = Init();
    }

    private async Task Init()
    {
        AppManager.Instance.ShowInTaskbar = true;

        if (DesignMode)
        {
            return;
        }

        var startup = Stopwatch.StartNew();
        //await ConfigHandler.InitBuiltinRouting(_config);
        await ConfigHandler.InitBuiltinDNS(_config);
        await ConfigHandler.InitBuiltinFullConfigTemplate(_config);
        await ProfileExManager.Instance.Init();
        // Downloaded preset lists go into the very first core config; a weekly refresh follows in the background.
        PresetListManager.Instance.LoadCached();
        PresetListManager.Instance.UpdateInBackgroundIfStale();
        await CoreManager.Instance.Init(_config, UpdateHandler);
        await CertPemManager.Instance.Init(_config);
        TaskManager.Instance.RegUpdateTask(_config, UpdateTaskHandler);
        ZapretWatchdog.Instance.Start(_config);
        BlockMapManager.Instance.Start(_config);
        TrafficSplitManager.Instance.Start(_config);
        KillSwitchManager.Instance.Start(_config);
        FailoverManager.Instance.SwitchRequested += (indexId, _, context) =>
            RxSchedulers.MainThreadScheduler.Schedule(async () =>
            {
                if (!FailoverManager.Instance.IsCurrent(_config, context)) return;
                await ProfilesViewModel.SetDefaultServer(indexId, context);
            });
        SwitchPause.Instance.Changed += CoreManager.Instance.RefreshCheckPolicy;
        FailoverManager.Instance.Start();
        SiteAutoFixManager.Instance.Start();
        StallWatchManager.Instance.ConnectionsPolled += (now, items) => ServiceJournal.Instance.Observe(_config, now, items);
        // The emergency mode was on when the app closed: the servers are probably still blocked.
        _ = EmergencyModeManager.Instance.ResumeAsync();
        StallWatchManager.Instance.Start();
        GameModeManager.Instance.Start();
        AntiCheatGuard.Instance.Start();
        BrowserBridgeManager.Instance.Apply(_config);
        NetworkResumeManager.Instance.RecoveryStarted += FailoverManager.Instance.NotifyReloaded;
        NetworkResumeManager.Instance.RecoveryStarted += ServiceJournal.Instance.CoreReloaded;
        NetworkResumeManager.Instance.CheckNetworkChanged += CoreManager.Instance.OnCheckNetworkChange;
        NetworkResumeManager.Instance.ReconnectRequested += cardChanged =>
        {
            var current = NetworkResumeManager.Instance.CaptureGuard(_config);
            RxSchedulers.MainThreadScheduler.Schedule(async () =>
            {
                if (!current()) return;
                await NetworkProfiles.ApplyForCurrentAsync(_config, current);
                if (!current()) return;
                if (cardChanged && ZapretManager.Instance.IsRunning
                    && ZapretManager.Instance.InterfaceIndex != ZapretManager.PhysicalInterfaceIndex())
                {
                    if (!current()) return;
                    await ZapretManager.Instance.StartAsync();
                }
                if (!current()) return;
                NoticeManager.Instance.Enqueue(AppText.ResumeReconnecting);
                await Reload(current, networkRecovery: true);
            });
        };
        NetworkResumeManager.Instance.Start();
        if (Utils.IsWindows())
        {
            // An autorun entry of an earlier build starts a second client at logon: two cores on the
            // same ports, two TUNs, two winws, and the reload loop that follows.
            _ = Task.Run(async () =>
            {
                if (_config.GuiItem.AutoRun)
                {
                    await AutoStartupHandler.UpdateTask(_config);
                }
                else
                {
                    AutoStartupHandler.RemoveLegacyAutoRuns();
                }
            });
        }

        // Files the antivirus took since the last start (WinDivert, winws, cores): explain instead of failing silently.
        _ = Task.Run(IntegrityCheck.Run);

        // zapret runs from the start, not only once a VPN core is up.
        if (ZapretManager.UsesTpws && _config.ZapretItem.Enabled && ZapretManager.Instance.IsInstalled)
        {
            _ = Task.Run(() => ConnectionRulesManager.Instance.SyncZapretAsync(_config));
        }
        // A one-off disconnected launch must not restart elevated and reapply ConnectOnStartup.
        else if (Utils.IsWindows() && !AppManager.Instance.StartDisconnected
            && _config.ZapretItem.Enabled && ZapretManager.Instance.IsInstalled)
        {
            if (!Utils.IsAdministrator())
            {
                NoticeManager.Instance.Enqueue(AppText.ZapretNeedsAdminRestart);
                await AppManager.Instance.RebootAsAdmin();
                return;
            }
            _ = ConnectionRulesManager.Instance.SyncZapretAsync(_config);
        }
        if (Utils.IsWindows() && _config.TgWsProxyItem.Enabled && TgWsProxyManager.Instance.IsInstalled)
        {
            _ = Task.Run(async () =>
            {
                var (ok, msg) = await TgWsProxyManager.Instance.StartAsync();
                if (!ok)
                {
                    NoticeManager.Instance.Enqueue($"TG WS Proxy: {msg}");
                }
            });
        }
        if (Utils.IsWindows() && _config.WarpItem.Enabled && WarpManager.IsRegistered(_config.WarpItem))
        {
            _ = Task.Run(async () =>
            {
                var (ok, msg) = await WarpProxyManager.Instance.StartAsync();
                if (ok)
                {
                    // +warp rules were built for "WARP off" (via VPN) if the core came up first.
                    AppEvents.CoreReloadRequested.Publish();
                }
                else
                {
                    NoticeManager.Instance.Enqueue($"WARP: {msg}");
                }
            });
        }

        // Self-update: drop files the previous update renamed, then look for a newer release once the
        // connection is up (GitHub is often reachable only through the VPN).
        _ = Task.Run(async () =>
        {
            AppUpdateManager.CleanupOldFiles();
            if (!AppUpdateManager.IsConfigured)
            {
                return;
            }
            await Task.Delay(TimeSpan.FromSeconds(45));
            try
            {
                using var ds = DownloadService.CreateDownloadServiceWithFallback();
                var release = await AppUpdateManager.Instance.CheckAsync(ds);
                if (release != null)
                {
                    AppUpdateManager.Instance.Available = release;
                    NoticeManager.Instance.Enqueue(string.Format(AppText.UpdateAvailableNotice, release.Tag));
                }
            }
            catch (Exception ex)
            {
                Logging.SaveLog("AppUpdate", ex);
            }
        });

        if (_config.GuiItem.EnableStatistics || _config.GuiItem.DisplayRealTimeSpeed)
        {
            await StatisticsManager.Instance.Init(_config, UpdateStatisticsHandler);
        }
        var beforeServers = startup.ElapsedMilliseconds;
        await RefreshServersDispatcherAsync();
        Logging.SaveLog($"Startup: initialization {beforeServers} ms, server list {startup.ElapsedMilliseconds - beforeServers} ms");
        await Reload();

        if (ProfilesViewModel != null)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(10));
                await ProfilesViewModel.AutoPickCoreForActiveAsync();
            });
        }
    }

    #endregion Init

    #region Actions

    private async Task UpdateHandler(bool notify, string msg)
    {
        NoticeManager.Instance.SendMessage(msg);
        if (notify)
        {
            NoticeManager.Instance.Enqueue(msg);
        }
        await Task.CompletedTask;
    }

    private Task UpdateTaskHandler(bool success, string msg) => UpdateTaskHandler(success, msg, null);

    private async Task UpdateTaskHandler(bool success, string msg, Func<bool>? canApply)
    {
        NoticeManager.Instance.SendMessageEx(msg);
        if (success)
        {
            var indexIdOld = _config.IndexId;
            await RefreshServersDispatcherAsync();

            // A subscription may replace the active server or a rule target outside the visible group.
            if (canApply != null)
            {
                await ReloadAfterSessionAsync(canApply);
            }
            else if (indexIdOld != _config.IndexId || _config.SubIndexId.IsNullOrEmpty())
            {
                await Reload();
            }
            else
            {
                // The activity config belongs to the current group.
                var profile = await AppManager.Instance.GetProfileItem(_config.IndexId);
                if (profile != null && profile.Subid == _config.SubIndexId)
                {
                    await Reload();
                }
            }

            if (_config.UiItem.EnableAutoAdjustMainLvColWidth)
            {
                await ProfilesViewModel.AdjustMainLvColWidth();
            }
        }
    }

    private async Task UpdateStatisticsHandler(ServerSpeedItem update)
    {
        if (!AppManager.Instance.ShowInTaskbar)
        {
            return;
        }
        AppEvents.DispatcherStatisticsRequested.Publish(update);
        await Task.CompletedTask;
    }

    #endregion Actions

    #region Servers && Groups

    private readonly SemaphoreSlim _refreshServersSemaphore = new(1, 1);

    private async Task RefreshServers()
    {
        await ProfilesViewModel.RefreshServersBiz();
        await StatusBarViewModel.RefreshServersBiz();

        // await Task.Delay(200);
    }

    private async Task RefreshServersDispatcherAsync()
    {
        //await Observable.Start(async () => await RefreshServers(), RxSchedulers.MainThreadScheduler);
        await _refreshServersSemaphore.WaitAsync();
        try
        {
            await Signal.FromAsync(async () =>
            {
                await RefreshServers();
                return RxVoid.Default;
            })
                .SubscribeOn(RxSchedulers.MainThreadScheduler)
                .ToTask();
        }
        finally
        {
            _refreshServersSemaphore.Release();
        }
    }

    private async Task RefreshSubscriptions()
    {
        //await Observable.Start(async () => await ProfilesViewModel.RefreshSubscriptions(), RxSchedulers.MainThreadScheduler);
        await Signal.FromAsync(async () =>
            {
                await ProfilesViewModel.RefreshSubscriptions();
                return RxVoid.Default;
            })
            .SubscribeOn(RxSchedulers.MainThreadScheduler)
            .ToTask();
    }

    #endregion Servers && Groups

    #region Add Servers

    public async Task AddServerAsync(EConfigType eConfigType)
    {
        ProfileItem item = new()
        {
            Subid = _config.SubIndexId,
            ConfigType = eConfigType,
            IsSub = false,
        };

        bool? ret = false;
        if (eConfigType is EConfigType.Custom or EConfigType.Outbound)
        {
            var addServer2ViewModel = new AddServer2ViewModel(item);
            ret = await AppManager.Instance.WindowDialog.ShowDialogAsync(addServer2ViewModel);
        }
        else if (eConfigType.IsGroupType())
        {
            var addGroupServerViewModel = new AddGroupServerViewModel(item);
            ret = await AppManager.Instance.WindowDialog.ShowDialogAsync(addGroupServerViewModel);
        }
        else
        {
            var addServerViewModel = new AddServerViewModel(item);
            ret = await AppManager.Instance.WindowDialog.ShowDialogAsync(addServerViewModel);
        }
        if (ret == true)
        {
            await RefreshServersDispatcherAsync();
            if (item.IndexId == _config.IndexId)
            {
                await Reload();
            }
        }
    }

    /// <summary>Adds servers from files (menu "From file" or drag and drop onto the window).</summary>
    public async Task ImportServerFilesAsync(IEnumerable<string> paths)
    {
        var messages = new List<string>();
        var added = 0;
        foreach (var path in paths.Where(File.Exists))
        {
            var result = await ServerFileImporter.ImportAsync(_config, path, _config.SubIndexId);
            added += result.Added;
            messages.Add(result.Message);
        }
        if (messages.Count == 0)
        {
            return;
        }
        if (added > 0)
        {
            await RefreshServersDispatcherAsync();
        }
        NoticeManager.Instance.Enqueue(string.Join(Environment.NewLine, messages));
    }

    public async Task AddServerViaClipboardAsync(string? clipboardData)
    {
        var stringData = clipboardData;
        if (clipboardData == null)
        {
            var result = await ReadTextFromClipboardInteraction.HandleSafe(RxVoid.Default);
            if (result.IsNullOrEmpty())
            {
                NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
                return;
            }
            stringData = result;
        }

        // A pasted subscription link (https://...) becomes a subscription and is fetched right away,
        // like in Happ and similar clients, instead of failing as a "server link".
        if (await TryAddSubscriptionUrlAsync(stringData))
        {
            return;
        }

        var ret = await ConfigHandler.AddBatchServers(_config, stringData, _config.SubIndexId, false);
        if (ret > 0)
        {
            await RefreshSubscriptions();
            await RefreshServersDispatcherAsync();
            NoticeManager.Instance.Enqueue(string.Format(ResUI.SuccessfullyImportedServerViaClipboard, ret));
        }
        else
        {
            NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
        }
    }

    /// <summary>True if <paramref name="text" /> is a single http(s) URL; it is then added as a subscription and updated.</summary>
    private async Task<bool> TryAddSubscriptionUrlAsync(string? text)
    {
        var url = text?.Trim();
        if (url.IsNullOrEmpty() || url.Contains('\n') || url.Contains(' ')
            || !(url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            || Utils.TryUri(url) is not { } uri)
        {
            return false;
        }

        var existing = await SQLiteHelper.Instance.TableAsync<SubItem>().FirstOrDefaultAsync(e => e.Url == url);
        if (existing == null)
        {
            var queryVars = Utils.ParseQueryString(uri.Query);
            await ConfigHandler.AddSubItem(_config, new SubItem
            {
                Id = string.Empty,
                Url = url,
                Remarks = queryVars["remarks"] ?? uri.Host,
            });
            existing = await SQLiteHelper.Instance.TableAsync<SubItem>().FirstOrDefaultAsync(e => e.Url == url);
        }
        if (existing == null)
        {
            NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
            return true;
        }

        await RefreshSubscriptions();
        await UpdateSubscriptionProcess(existing.Id, false);
        return true;
    }

    public async Task AddServerViaScanAsync()
    {
        var result = await ScanScreenInteraction.HandleSafe(RxVoid.Default);
        await ScanScreenResult(result);
    }

    public async Task ScanScreenResult(byte[]? bytes)
    {
        var result = QRCodeUtils.ParseBarcode(bytes);
        await AddScanResultAsync(result);
    }

    public async Task AddServerViaImageAsync()
    {
        var imageFileName = await BrowseImageFileInteraction.HandleSafe(RxVoid.Default);
        await ScanImageResult(imageFileName);
    }

    public async Task ScanImageResult(string fileName)
    {
        if (fileName.IsNullOrEmpty())
        {
            return;
        }

        var result = QRCodeUtils.ParseBarcode(fileName);
        await AddScanResultAsync(result);
    }

    private async Task AddScanResultAsync(string? result)
    {
        if (result.IsNullOrEmpty())
        {
            NoticeManager.Instance.Enqueue(ResUI.NoValidQRcodeFound);
        }
        else
        {
            var ret = await ConfigHandler.AddBatchServers(_config, result, _config.SubIndexId, false);
            if (ret > 0)
            {
                await RefreshSubscriptions();
                await RefreshServersDispatcherAsync();
                NoticeManager.Instance.Enqueue(ResUI.SuccessfullyImportedServerViaScan);
            }
            else
            {
                NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
            }
        }
    }

    #endregion Add Servers

    #region Subscription

    private async Task SubSettingAsync()
    {
        var subSettingViewModel = new SubSettingViewModel();
        if (await AppManager.Instance.WindowDialog.ShowDialogAsync(subSettingViewModel) == true)
        {
            await RefreshSubscriptions();
        }
    }

    public async Task UpdateSubscriptionProcess(string subId, bool blProxy)
    {
        await Task.Run(async () =>
        {
            var handler = new SubscriptionHandler(_config, blProxy, ManualSubscriptionResultAsync)
            {
                Review = update => Signal.FromAsync(async () =>
                {
                    var review = new SubscriptionReviewViewModel(update);
                    await AppManager.Instance.WindowDialog.ShowDialogAsync(review);
                    return review.Decision;
                }).SubscribeOn(RxSchedulers.MainThreadScheduler).ToTask()
            };
            await handler.UpdateProcess(subId);
        });
    }

    private async Task ManualSubscriptionResultAsync(bool changed, string message)
    {
        if (changed && SwitchPause.Instance.Current.ProfileHeld)
        {
            var generation = NetworkResumeManager.Instance.NetworkGeneration;
            NoticeManager.Instance.Enqueue(AppText.SubReloadDeferred);
            await SwitchPause.Instance.WaitForReleaseAsync();
            if (generation != NetworkResumeManager.Instance.NetworkGeneration) return;
        }
        await UpdateTaskHandler(changed, message, SwitchPause.Instance.CaptureProfileGuard());
    }

    private async Task UndoSubscriptionAsync()
    {
        if (await CurrentGroupAsync() is not { } group) return;
        if (SubscriptionUpdate.Last(group.Id) is not { } update)
        {
            NoticeManager.Instance.Enqueue(AppText.SubUndoNone);
            return;
        }
        if (!await ConfirmInteraction.HandleSafe(string.Format(AppText.SubUndoConfirm, update.Before.Count))) return;
        var guard = SwitchPause.Instance.CaptureProfileGuard();
        if (!guard() || !await update.UndoAsync())
        {
            NoticeManager.Instance.Enqueue(AppText.SubNotApplied);
            return;
        }
        await ManualSubscriptionResultAsync(true, AppText.SubRestored);
    }

    #endregion Subscription

    #region Setting

    private async Task OptionSettingAsync()
    {
        var settingViewModel = new OptionSettingViewModel();
        var ret = await AppManager.Instance.WindowDialog.ShowDialogAsync(settingViewModel);
        if (ret == true)
        {
            MainGirdOrientation = _config.UiItem.MainGirdOrientation;
            RxSchedulers.MainThreadScheduler.Schedule(async () =>
            {
                await StatusBarViewModel.InboundDisplayStatus();
            });
            await Reload();
        }
    }

    private async Task RoutingSettingAsync()
    {
        var routingSettingViewModel = new RoutingSettingViewModel();
        var ret = await AppManager.Instance.WindowDialog.ShowDialogAsync(routingSettingViewModel);
        if (ret == true)
        {
            await ConfigHandler.InitBuiltinRouting(_config);
            RxSchedulers.MainThreadScheduler.Schedule(async () =>
            {
                await StatusBarViewModel.RefreshRoutingsMenu();
            });
            await Reload();
        }
    }

    private async Task DNSSettingAsync()
    {
        var dnsSettingViewModel = new DNSSettingViewModel();
        var ret = await AppManager.Instance.WindowDialog.ShowDialogAsync(dnsSettingViewModel);
        if (ret == true)
        {
            await Reload();
        }
    }

    private async Task FullConfigTemplateAsync()
    {
        var fullConfigTemplateViewModel = new FullConfigTemplateViewModel();
        var ret = await AppManager.Instance.WindowDialog.ShowDialogAsync(fullConfigTemplateViewModel);
        if (ret == true)
        {
            await Reload();
        }
    }

    private async Task ClearServerStatistics()
    {
        await StatisticsManager.Instance.ClearAllServerStatistics();
        await RefreshServersDispatcherAsync();
    }

    private async Task OpenTheFileLocation()
    {
        var path = Utils.StartupPath();
        if (Utils.IsWindows())
        {
            ProcUtils.ProcessStart(path);
        }
        else if (Utils.IsLinux())
        {
            ProcUtils.ProcessStart("xdg-open", path);
        }
        else if (Utils.IsMacOS())
        {
            ProcUtils.ProcessStart("open", path);
        }
        await Task.CompletedTask;
    }

    #endregion Setting

    #region core job

    private bool _hasNextReloadJob = false;
    private readonly SemaphoreSlim _reloadSemaphore = new(1, 1);

    private readonly ReloadBatch _reloadBatch;

    public Task<bool> ReloadAfterSessionAsync(Func<bool> current)
    {
        var generation = NetworkResumeManager.Instance.NetworkGeneration;
        return _reloadBatch.RequestAsync(() => CoreManager.Instance.ChecksConnected && !KillSwitchManager.Instance.IsEngaged
            && generation == NetworkResumeManager.Instance.NetworkGeneration && current());
    }

    public Task Reload() => Reload(null);

    private async Task<bool> ReloadTrialAsync(ServerTrial.Change change)
    {
        bool loaded;
        try { loaded = await Reload(change.Current, trial: change); }
        catch (Exception ex)
        {
            Logging.SaveLog($"Server trial: {ex.GetType().Name}");
            loaded = false;
        }
        if (!change.Applied || _config.IndexId != change.Target.IndexId) return false;
        var saved = await ConfigHandler.SaveConfig(_config);
        await ProfilesViewModel.RefreshServers();
        return loaded && saved == 0;
    }

    private async Task<bool> Reload(Func<bool>? canApply, bool networkRecovery = false, ServerTrial.Change? trial = null)
    {
        // A scheduled reload must keep its guard instead of queuing an unconditional reload.
        if (!await _reloadSemaphore.WaitAsync(canApply == null ? 0 : Timeout.Infinite))
        {
            _hasNextReloadJob = true;
            Logging.SaveLog("Reload: another reload is running, queued");
            return false;
        }
        var reloadWatch = Stopwatch.StartNew();

        if (DesignMode || canApply?.Invoke() == false)
        {
            _reloadSemaphore.Release();
            return false;
        }

        var deferred = trial != null;
        try
        {
            SetReloadEnabled(false);

            RxSchedulers.MainThreadScheduler.Schedule(() =>
            {
                if (TabMainSelectedIndex < 0)
                {
                    TabMainSelectedIndex = 0;
                }
            });
            var profileItem = trial?.Target ?? await ConfigHandler.GetDefaultServer(_config);
            if (profileItem == null)
            {
                CoreManager.Instance.Progress = new(_config.IndexId) { Phase = ConnectionProgress.Stage.Failed };
                NoticeManager.Instance.Enqueue(ResUI.CheckServerSettings);
                return false;
            }
            Logging.SaveLog($"Reload: start, server {profileItem.Remarks}");
            var buildConfig = trial == null ? _config : _config.RuleDraft();
            if (trial != null) buildConfig.IndexId = profileItem.IndexId;
            var allResult = await CoreConfigContextBuilder.BuildAll(buildConfig, profileItem);
            if (NoticeManager.Instance.NotifyValidatorResult(allResult.CombinedValidatorResult) && !allResult.Success)
            {
                if (trial == null) CoreManager.Instance.Progress = new(profileItem.IndexId) { Phase = ConnectionProgress.Stage.Failed };
                return false;
            }

            deferred = !await Task.Run(async () =>
            {
                if (!await CoreManager.Instance.TryLoadCore(allResult.MainResult.Context, allResult.PreSocksResult?.Context, canApply, networkRecovery, trial))
                    return false;
                await SysProxyHandler.UpdateSysProxy(_config, false);
                await Task.Delay(1000);
                return true;
            });
            if (deferred) return false;
            RxSchedulers.MainThreadScheduler.Schedule(async () =>
            {
                var result = await StatusBarViewModel.TestServerAvailability();
                if (result == null || profileItem.IndexId.IsNullOrEmpty())
                {
                    return;
                }

                await ProfilesViewModel.SetSpeedTestResult(new()
                {
                    IndexId = profileItem.IndexId,
                    IpInfo = result.Ip,
                    Delay = result.Time > 0 ? result.Time.ToString() : null
                });
            });

            var showClashUI = AppManager.Instance.IsRunningCore(ECoreType.sing_box);
            if (showClashUI)
            {
                //await Observable.Start(async () =>
                //{
                //    await ClashProxiesViewModel.ProxiesReload();
                //}, RxSchedulers.MainThreadScheduler);
                // Never let the Clash API hold the reload: while it hangs, every later reload
                // (switching servers, rule changes) is only queued and silently waits.
                var proxiesReload = Signal.FromAsync(async () =>
                    {
                        await ClashProxiesViewModel.ProxiesReload();
                        return RxVoid.Default;
                    }).SubscribeOn(RxSchedulers.MainThreadScheduler)
                    .ToTask();
                if (await Task.WhenAny(proxiesReload, Task.Delay(TimeSpan.FromSeconds(5))) != proxiesReload)
                {
                    Logging.SaveLog("Reload: Clash proxies list did not load within 5 s, skipped");
                }
            }

            ReloadResult(showClashUI);
            return true;
        }
        finally
        {
            if (!deferred || trial?.Applied == true)
            {
                FailoverManager.Instance.NotifyReloaded();
                SiteAutoFixManager.Instance.NotifyCoreReloaded();
                ServiceJournal.Instance.CoreReloaded();
            }
            Logging.SaveLog($"Reload: done in {reloadWatch.ElapsedMilliseconds} ms{(_hasNextReloadJob ? ", running the queued one" : "")}");
            SetReloadEnabled(true);
            _reloadSemaphore.Release();
            //If there is a next reload job, execute it.
            if (_hasNextReloadJob)
            {
                _hasNextReloadJob = false;
                await Reload();
            }
        }
    }

    private void ReloadResult(bool showClashUI)
    {
        RxSchedulers.MainThreadScheduler.Schedule(() =>
        {
            ShowClashUI = showClashUI;
            if (!showClashUI || TabMainSelectedIndex < 0)
            {
                TabMainSelectedIndex = 0;
            }
        });
    }

    private void SetReloadEnabled(bool enabled)
    {
        RxSchedulers.MainThreadScheduler.Schedule(() => BlReloadEnabled = enabled);
    }

    #endregion core job

    #region Presets

    public async Task ApplyRegionalPreset(EPresetType type)
    {
        await ConfigHandler.ApplyRegionalPreset(_config, type);
        await ConfigHandler.InitRouting(_config);
        RxSchedulers.MainThreadScheduler.Schedule(async () =>
        {
            await StatusBarViewModel.RefreshRoutingsMenu();
        });

        await ConfigHandler.SaveConfig(_config);
        using var downloadService = await DownloadService.CreateDownloadServiceWithCheck();
        await new UpdateService(downloadService, _config, UpdateTaskHandler).UpdateGeoFileAll();
        await Reload();
    }

    #endregion Presets
}
