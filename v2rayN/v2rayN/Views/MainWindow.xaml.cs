using System.Windows.Controls;
using System.Windows.Media;
using MaterialDesignThemes.Wpf;
using v2rayN.Base;
using v2rayN.Manager;

namespace v2rayN.Views;

public partial class MainWindow
{
    private static Config _config;
    private readonly SingleReplaceableDisposable _layoutBindingsDisposable = new();
    private CheckUpdateView? _checkUpdateView;
    private BackupAndRestoreView? _backupAndRestoreView;

    public MainWindow()
    {
        InitializeComponent();

        _config = AppManager.Instance.Config;
        ThreadPool.RegisterWaitForSingleObject(App.ProgramStarted, OnProgramStarted, null, -1, false);

        App.Current.SessionEnding += Current_SessionEnding;
        Closing += MainWindow_Closing;
        BrowserBridgeManager.Instance.ServiceRequested += OnServiceRequested;
        Closed += (_, _) => BrowserBridgeManager.Instance.ServiceRequested -= OnServiceRequested;
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        menuSettingsSetUWP.Click += MenuSettingsSetUWP_Click;
        menuClose.Click += MenuClose_Click;
        menuCheckUpdate.Click += MenuCheckUpdate_Click;
        btnNewUpdate.Click += MenuCheckUpdate_Click;
        menuBackupAndRestore.Click += MenuBackupAndRestore_Click;

        // Servers from files: menu, or drop .conf / .json files anywhere on the window.
        menuAddServerViaFile.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = AppText.ImportFileFilter, Multiselect = true };
            if (dlg.ShowDialog() == true)
            {
                _ = ViewModel?.ImportServerFilesAsync(dlg.FileNames);
            }
        };
        AllowDrop = true;
        DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                _ = ViewModel?.ImportServerFilesAsync(files);
            }
        };

        // First-run wizard, the first time the window is actually shown (the app may start in the tray).
        var wizardChecked = false;
        IsVisibleChanged += async (_, e) =>
        {
            if (wizardChecked || e.NewValue is not true || ViewModel is null)
            {
                return;
            }
            wizardChecked = true;
            if (await FirstRunWindow.ShouldShowAsync(_config))
            {
                new FirstRunWindow(text => ViewModel.AddServerViaClipboardAsync(text)) { Owner = this }.ShowDialog();
                // Right after the setup wizard: a short tour of what is where.
                if (_config.TourShown != true)
                {
                    _config.TourShown = true;
                    await ConfigHandler.SaveConfig(_config);
                    new TourWindow { Owner = this }.ShowDialog();
                }
            }
        };

        pbTheme.Content ??= new ThemeSettingView();
        btnAppearance.Click += (_, _) => popAppearance.IsOpen = !popAppearance.IsOpen;
        btnSettings.Click += (_, _) =>
        {
            btnSettings.ContextMenu.PlacementTarget = btnSettings;
            btnSettings.ContextMenu.IsOpen = true;
        };

        pageRules.Content = new ConnectionRulesView { ViewModel = new ConnectionRulesViewModel(
            guard => ViewModel?.ReloadAfterSessionAsync(guard) ?? Task.FromResult(false)) };
        pageZapret.Content = new ZapretView { ViewModel = new ZapretViewModel() };
        pageTelegram.Content = new TgWsProxyView { ViewModel = new TgWsProxyViewModel() };
        pageWarp.Content = new WarpView { ViewModel = new WarpViewModel() };
        pageHelp.Content = new HelpView();
        navServers.Checked += (_, _) => ShowPage(pageServers);
        navRules.Checked += (_, _) => ShowPage(pageRules);
        navLog.Checked += (_, _) => ShowPage(pageLog);
        foreach (var (nav, page) in new (MenuItem, FrameworkElement)[]
                 {
                     (navZapret, pageZapret), (navTelegram, pageTelegram), (navWarp, pageWarp),
                     (navConnections, pageConnections), (navGroups, pageGroups), (navHelp, pageHelp),
                 })
        {
            nav.Click += (_, _) =>
            {
                navServers.IsChecked = navRules.IsChecked = navLog.IsChecked = false;
                ShowPage(page);
                navMore.SetResourceReference(ForegroundProperty, "DetourAccentBrush");
            };
        }

        this.WhenActivated(disposables =>
        {
            //servers
            this.BindCommand(ViewModel, vm => vm.AddVmessServerCmd, v => v.menuAddVmessServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddVlessServerCmd, v => v.menuAddVlessServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddShadowsocksServerCmd, v => v.menuAddShadowsocksServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddSocksServerCmd, v => v.menuAddSocksServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddHttpServerCmd, v => v.menuAddHttpServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddTrojanServerCmd, v => v.menuAddTrojanServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddHysteria2ServerCmd, v => v.menuAddHysteria2Server).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddTuicServerCmd, v => v.menuAddTuicServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddWireguardServerCmd, v => v.menuAddWireguardServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddAnytlsServerCmd, v => v.menuAddAnytlsServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddNaiveServerCmd, v => v.menuAddNaiveServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddMasqueServerCmd, v => v.menuAddMasqueServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddCustomServerCmd, v => v.menuAddCustomServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddCustomOutboundServerCmd, v => v.menuAddCustomOutboundServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddPolicyGroupServerCmd, v => v.menuAddPolicyGroupServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddProxyChainServerCmd, v => v.menuAddProxyChainServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddServerViaClipboardCmd, v => v.menuAddServerViaClipboard).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddServerViaScanCmd, v => v.menuAddServerViaScan).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddServerViaImageCmd, v => v.menuAddServerViaImage).DisposeWith(disposables);

            //sub
            this.BindCommand(ViewModel, vm => vm.SubSettingCmd, v => v.menuSubSetting).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SubUndoCmd, v => v.menuSubUndo).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SubUpdateCmd, v => v.menuSubUpdate).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SubUpdateViaProxyCmd, v => v.menuSubUpdateViaProxy).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SubGroupUpdateCmd, v => v.menuSubGroupUpdate).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SubGroupUpdateViaProxyCmd, v => v.menuSubGroupUpdateViaProxy).DisposeWith(disposables);

            //setting
            this.BindCommand(ViewModel, vm => vm.OptionSettingCmd, v => v.menuOptionSetting).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RoutingSettingCmd, v => v.menuRoutingSetting).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.DNSSettingCmd, v => v.menuDNSSetting).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.FullConfigTemplateCmd, v => v.menuFullConfigTemplate).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.GlobalHotkeySettingCmd, v => v.menuGlobalHotkeySetting).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RebootAsAdminCmd, v => v.menuRebootAsAdmin).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ClearServerStatisticsCmd, v => v.menuClearServerStatistics).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.OpenTheFileLocationCmd, v => v.menuOpenTheFileLocation).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RegionalPresetDefaultCmd, v => v.menuRegionalPresetsDefault).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RegionalPresetRussiaCmd, v => v.menuRegionalPresetsRussia).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RegionalPresetIranCmd, v => v.menuRegionalPresetsIran).DisposeWith(disposables);

            this.BindCommand(ViewModel, vm => vm.ReloadCmd, v => v.menuReload).DisposeWith(disposables);

            //groups
            this.BindCommand(ViewModel, vm => vm.NewGroupCmd, v => v.menuGroupNew).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RenameGroupCmd, v => v.menuGroupRename).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.DeleteGroupCmd, v => v.menuGroupDelete).DisposeWith(disposables);
            ViewModel.AskTextInteraction.RegisterHandler(interaction =>
            {
                interaction.SetOutput(TextPromptWindow.Ask(this, interaction.Input.Prompt, interaction.Input.Initial));
            }).DisposeWith(disposables);
            ViewModel.ConfirmInteraction.RegisterHandler(interaction =>
            {
                interaction.SetOutput(TextPromptWindow.Confirm(this, interaction.Input));
            }).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.BlReloadEnabled, v => v.menuReload.IsEnabled).DisposeWith(disposables);

            this.OneWayBind(ViewModel, vm => vm.BlNewUpdate, v => v.btnNewUpdate.Visibility).DisposeWith(disposables);

            _layoutBindingsDisposable.DisposeWith(disposables);
            BindPages(disposables);

            this.WhenAnyValue(v => v.ViewModel.StatusBarViewModel)
                .Subscribe(vm => ViewHost.Show(contentStatusBarView, vm))
                .DisposeWith(disposables);

            ViewModel.ReadTextFromClipboardInteraction.RegisterHandler(interaction =>
            {
                var clipboardData = WindowsUtils.GetClipboardData();
                interaction.SetOutput(clipboardData);
            }).DisposeWith(disposables);

            ViewModel.ScanScreenInteraction.RegisterHandler(interaction =>
            {
                ShowHideWindow(false);
                if (Application.Current?.MainWindow is { } window)
                {
                    var bytes = QRCodeWindowsUtils.CaptureScreen(window);
                    interaction.SetOutput(bytes);
                }
                ShowHideWindow(true);
            }).DisposeWith(disposables);

            ViewModel.BrowseImageFileInteraction.RegisterHandler(interaction =>
            {
                if (UI.OpenFileDialog(out var fileName, "PNG|*.png|All|*.*") != true)
                {
                    interaction.SetOutput(null);
                    return;
                }
                interaction.SetOutput(fileName);
            }).DisposeWith(disposables);

            ViewModel.ShowHideWindowInteraction.RegisterHandler(interaction =>
            {
                ShowHideWindow(interaction.Input);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            AppEvents.SendSnackMsgRequested
              .AsObservable()
              .ObserveOn(RxSchedulers.MainThreadScheduler)
              .Subscribe(async content => await DelegateSnackMsg(content))
              .DisposeWith(disposables);

            AppEvents.FilesRemovedDetected
              .AsObservable()
              .ObserveOn(RxSchedulers.MainThreadScheduler)
              .Subscribe(async missing => await OnFilesRemoved(missing))
              .DisposeWith(disposables);

            AppEvents.AppExitRequested
              .AsObservable()
              .ObserveOn(RxSchedulers.MainThreadScheduler)
              .Subscribe(_ => StorageUI())
              .DisposeWith(disposables);

            AppEvents.ShutdownRequested
             .AsObservable()
             .ObserveOn(RxSchedulers.MainThreadScheduler)
             .Subscribe(Shutdown)
             .DisposeWith(disposables);
        });

        Title = $"{Utils.GetVersion()} - {(Utils.IsAdministrator() ? ResUI.RunAsAdmin : ResUI.NotRunAsAdmin)}";
        txtAppSubtitle.Text = $"v{AppUpdateManager.CurrentVersion} ·{(Utils.IsAdministrator() ? "ADMIN" : "USER")}";
        txtAppSubtitle.ToolTip = Utils.IsAdministrator() ? ResUI.RunAsAdmin : ResUI.NotRunAsAdmin;
        if (_config.UiItem.AutoHideStartup)
        {
            WindowState = WindowState.Minimized;
        }

        if (!_config.GuiItem.EnableHWA)
        {
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        }

        AddHelpMenuItem();
        WindowsManager.Instance.RegisterGlobalHotkey(_config, OnHotkeyHandler, null);
    }

    #region Event

    private void OnProgramStarted(object state, bool timeout)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            ShowHideWindow(true);
        });
    }

    private async Task DelegateSnackMsg(string content)
    {
        MainSnackbar.MessageQueue?.Enqueue(content);
        await Task.CompletedTask;
    }

    /// <summary>Files Detour had are gone (antivirus): explain, then exclude + re-download, or only re-download.</summary>
    private async Task OnFilesRemoved(List<string> missing)
    {
        var names = string.Join("\n", missing.Select(m => "• " + Path.GetFileName(m)));
        var answer = MessageBox.Show(this, string.Format(AppText.IntegrityText, names), AppText.IntegrityTitle,
            MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
        if (answer == MessageBoxResult.Cancel)
        {
            return;
        }
        var notes = new List<string>();
        if (answer == MessageBoxResult.Yes)
        {
            // Exclusion first: otherwise the antivirus takes the fresh copy again.
            notes.Add(await IntegrityCheck.AddDefenderExclusionAsync() ?? AppText.IntegrityExclusionAdded);
        }
        var restored = await Task.Run(() => IntegrityCheck.RestoreAsync(missing));
        if (restored.IsNotEmpty())
        {
            notes.Add(restored);
        }
        MessageBox.Show(this, string.Join("\n\n", notes), AppText.IntegrityTitle, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnHotkeyHandler(EGlobalHotkey e)
    {
        switch (e)
        {
            case EGlobalHotkey.ShowForm:
                ShowHideWindow(null);
                break;

            case EGlobalHotkey.SystemProxyClear:
            case EGlobalHotkey.SystemProxySet:
            case EGlobalHotkey.SystemProxyUnchanged:
            case EGlobalHotkey.SystemProxyPac:
                AppEvents.SysProxyChangeRequested.Publish((ESysProxyType)((int)e - 1));
                break;
        }
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        e.Cancel = true;
        ShowHideWindow(false);
    }

    private async void Current_SessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        Logging.SaveLog("Current_SessionEnding");
        StorageUI();
        await AppManager.Instance.AppExitAsync(false);
    }

    private void Shutdown(bool obj)
    {
        Application.Current.Shutdown();
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.IsKeyDown(Key.LeftCtrl) || Keyboard.IsKeyDown(Key.RightCtrl))
        {
            switch (e.Key)
            {
                case Key.K:
                    navServers.IsChecked = true;
                    if (tabProfiles.Content is ProfilesView profiles) profiles.FocusSearch();
                    e.Handled = true;
                    break;

                case Key.V:
                    if (Keyboard.FocusedElement is TextBox)
                    {
                        return;
                    }
                    AddServerViaClipboardAsync().ContinueWith(_ => { });

                    break;

                case Key.S:
                    ScanScreenTaskAsync().ContinueWith(_ => { });
                    break;
            }
        }
        else
        {
            if (e.Key == Key.F5)
            {
                ViewModel?.Reload();
            }
        }
    }

    private void MenuClose_Click(object sender, RoutedEventArgs e)
    {
        StorageUI();
        ShowHideWindow(false);
    }

    private void MenuSettingsSetUWP_Click(object sender, RoutedEventArgs e)
    {
        ProcUtils.ProcessStart(Utils.GetBinPath("EnableLoopback.exe"));
    }

    public async Task AddServerViaClipboardAsync()
    {
        var clipboardData = WindowsUtils.GetClipboardData();
        if (clipboardData.IsNotEmpty() && ViewModel != null)
        {
            await ViewModel.AddServerViaClipboardAsync(clipboardData);
        }
    }

    private async Task ScanScreenTaskAsync()
    {
        ShowHideWindow(false);

        if (Application.Current?.MainWindow is Window window)
        {
            var bytes = QRCodeWindowsUtils.CaptureScreen(window);
            await ViewModel?.ScanScreenResult(bytes);
        }

        ShowHideWindow(true);
    }

    private void MenuCheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        _checkUpdateView ??= new CheckUpdateView();
        _checkUpdateView.ViewModel = ViewModel?.CheckUpdateViewModel;
        DialogHost.Show(_checkUpdateView, "RootDialog");

        AppEvents.HasUpdateNotified.Publish(false);
    }

    private void MenuBackupAndRestore_Click(object sender, RoutedEventArgs e)
    {
        _backupAndRestoreView ??= new BackupAndRestoreView();
        _backupAndRestoreView.ViewModel = ViewModel?.BackupAndRestoreViewModel;
        DialogHost.Show(_backupAndRestoreView, "RootDialog");
    }

    #endregion Event

    #region UI

    public void ShowHideWindow(bool? blShow)
    {
        var bl = blShow ?? !AppManager.Instance.ShowInTaskbar;
        if (bl)
        {
            this?.Show();
            if (this?.WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }
            this?.Activate();
            this?.Focus();
        }
        else
        {
            this?.Hide();
        }
        AppManager.Instance.ShowInTaskbar = bl;
    }

    protected override void OnLoaded(object? sender, RoutedEventArgs e)
    {
        base.OnLoaded(sender, e);
        if (_config.UiItem.AutoHideStartup)
        {
            ShowHideWindow(false);
        }
    }

    private void StorageUI()
    {
        ConfigHandler.SaveWindowSizeItem(_config, GetType().Name, Width, Height);
    }

    private void WindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) brandText.Visibility = e.NewSize.Width < 980 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ServersSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Keep the list reachable when the user expands settings or several warnings are visible.
        panelScroll.MaxHeight = Math.Max(150, e.NewSize.Height - 218);
    }

    private void BindPages(MultipleDisposable disposables)
    {
        this.WhenAnyValue(v => v.ViewModel.ProfilesViewModel)
            .Subscribe(vm => ViewHost.Show(tabProfiles, vm))
            .DisposeWith(disposables);
        this.WhenAnyValue(v => v.ViewModel.MsgViewModel)
            .Subscribe(vm => ViewHost.Show(tabMsgView, vm))
            .DisposeWith(disposables);
        this.WhenAnyValue(v => v.ViewModel.StatusBarViewModel)
            .Where(sb => sb != null)
            .Subscribe(sb => connectionPanel.Content = new ConnectionPanelView { ViewModel = new ConnectionPanelViewModel(sb) })
            .DisposeWith(disposables);
        this.WhenAnyValue(v => v.ViewModel.ClashProxiesViewModel)
            .Subscribe(vm => ViewHost.Show(tabClashProxies, vm))
            .DisposeWith(disposables);
        this.WhenAnyValue(v => v.ViewModel.ClashConnectionsViewModel)
            .Subscribe(vm => ViewHost.Show(tabClashConnections, vm))
            .DisposeWith(disposables);

        // Connections and policy groups come from the Clash API, shown only when a core provides it.
        this.OneWayBind(ViewModel, vm => vm.ShowClashUI, v => v.navConnections.Visibility).DisposeWith(disposables);
        this.OneWayBind(ViewModel, vm => vm.ShowClashUI, v => v.navGroups.Visibility).DisposeWith(disposables);
    }

    /// <summary>Home page tools: site check and block check sit on the rules page.</summary>
    public void ShowRulesPage() => navRules.IsChecked = true;

    internal async Task ShowServiceRuleAsync(string host)
    {
        ShowRulesPage();
        if (pageRules.Content is not ConnectionRulesView { ViewModel: { } rules } view) return;
        view.RulePreviewPanel.ScrollToHome();
        await rules.PreviewServiceAsync(host);
    }

    private void OnServiceRequested(string id) => Dispatcher.BeginInvoke(() => ShowServices(id));

    internal void ShowServices(string? id = null)
    {
        if (id != null) ShowHideWindow(true);
        var window = OwnedWindows.OfType<ServicesWindow>().FirstOrDefault() ?? new ServicesWindow { Owner = this };
        if (id != null) window.Model.Open(id);
        if (window.IsVisible) window.Activate();
        else window.Show();
    }

    private void ShowPage(FrameworkElement page)
    {
        navMore.ClearValue(ForegroundProperty);
        foreach (var p in new FrameworkElement[] { pageServers, pageRules, pageZapret, pageTelegram, pageWarp, pageConnections, pageGroups, pageLog, pageHelp })
        {
            p.Visibility = p == page ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void AddHelpMenuItem()
    {
        var coreInfo = CoreInfoManager.Instance.GetCoreInfo();
        foreach (var it in coreInfo
            .Where(t => t.CoreType is not ECoreType.v2fly
                        and not ECoreType.hysteria))
        {
            var item = new MenuItem()
            {
                Tag = it.Url.Replace(@"/releases", ""),
                Header = string.Format(ResUI.menuWebsiteItem, it.CoreType.ToString().Replace("_", " ")).UpperFirstChar()
            };
            item.Click += MenuItem_Click;
            menuHelp.Items.Add(item);
        }
    }

    private void MenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem item)
        {
            ProcUtils.ProcessStart(item.Tag.ToString());
        }
    }

    #endregion UI
}
