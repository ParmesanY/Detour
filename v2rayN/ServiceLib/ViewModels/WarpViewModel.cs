namespace ServiceLib.ViewModels;

/// <summary>The WARP page: device registration and the local WARP proxy that "+warp" rules use.</summary>
public partial class WarpViewModel : MyReactiveObject
{
    public ReactiveCommand<RxVoid, RxVoid> RegisterCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> StartCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> StopCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> TestCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ApplyPortCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ApplyEndpointCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> OpenLogCmd { get; }

    public IReadOnlyList<string> Endpoints { get; } = WarpManager.Endpoints;

    [Reactive] public partial bool IsRegistered { get; set; }
    [Reactive] public partial bool IsRunning { get; set; }
    [Reactive] public partial bool IsBusy { get; set; }
    [Reactive] public partial bool Enabled { get; set; }
    [Reactive] public partial bool Noise { get; set; }

    /// <summary>Index into <see cref="UsqueCore.Modes" />: WireGuard, MASQUE (HTTP/3), MASQUE over HTTP/2.</summary>
    [Reactive] public partial int ModeIndex { get; set; }

    public IReadOnlyList<string> ModeNames { get; } = [AppText.WarpModeWireGuard, AppText.WarpModeMasque, AppText.WarpModeMasqueH2];
    [Reactive] public partial bool NoRulesHint { get; set; }
    [Reactive] public partial string PortText { get; set; } = string.Empty;
    [Reactive] public partial string EndpointText { get; set; } = string.Empty;
    [Reactive] public partial string StateText { get; set; } = string.Empty;
    [Reactive] public partial string DeviceText { get; set; } = string.Empty;
    [Reactive] public partial string ProgressText { get; set; } = string.Empty;

    private bool _loading;

    public WarpViewModel()
    {
        _config = AppManager.Instance.Config;
        var notBusy = this.WhenAnyValue(x => x.IsBusy).Select(b => !b);
        var canRun = this.WhenAnyValue(x => x.IsBusy, x => x.IsRegistered, (b, r) => !b && r);

        RegisterCmd = ReactiveCommand.CreateFromTask(RegisterAsync, notBusy);
        StartCmd = ReactiveCommand.CreateFromTask(StartAsync, canRun);
        StopCmd = ReactiveCommand.CreateFromTask(StopAsync, notBusy);
        TestCmd = ReactiveCommand.CreateFromTask(TestAsync, canRun);
        ApplyPortCmd = ReactiveCommand.CreateFromTask(ApplyPortAsync, notBusy);
        ApplyEndpointCmd = ReactiveCommand.CreateFromTask(ApplyEndpointAsync, notBusy);
        OpenLogCmd = ReactiveCommand.Create(() =>
        {
            if (File.Exists(WarpProxyManager.LogPath))
            {
                ProcUtils.ProcessStart(WarpProxyManager.LogPath);
            }
        });

        Refresh();

        // The proxy is started at app start (after this page was built) and from the tray menu;
        // follow its real state and the saved switch.
        WarpProxyManager.Instance.StateChanged += () => RxSchedulers.MainThreadScheduler.Schedule(Refresh);
        // Rules are edited on another page: re-check whether any of them use WARP.
        AppEvents.CoreReloadRequested.AsObservable()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(_ => RefreshRulesHint());

        this.WhenAnyValue(x => x.Enabled).Skip(1).SubscribeAsync(async v =>
        {
            if (_loading)
            {
                return;
            }
            await RunBusy(async () =>
            {
                var (_, msg) = await WarpProxyManager.Instance.SetEnabledAsync(v);
                ProgressText = msg;
                Refresh();
            });
        });

        this.WhenAnyValue(x => x.Noise).Skip(1).SubscribeAsync(async v =>
        {
            if (_loading)
            {
                return;
            }
            _config.WarpItem.Noise = v;
            await ConfigHandler.SaveConfig(_config);
            await RunBusy(RestartIfRunning);
        });

        this.WhenAnyValue(x => x.ModeIndex).Skip(1).SubscribeAsync(async i =>
        {
            if (_loading || i < 0 || i >= UsqueCore.Modes.Count)
            {
                return;
            }
            _config.WarpItem.Mode = UsqueCore.Modes[i];
            await ConfigHandler.SaveConfig(_config);
            await RunBusy(RestartIfRunning);
            Refresh();
        });
    }

    private void Refresh()
    {
        _loading = true;
        try
        {
            var item = _config.WarpItem;
            // MASQUE registers by itself on the first start.
            IsRegistered = WarpManager.IsRegistered(item) || UsqueCore.UsesUsque(item);
            Enabled = item.Enabled;
            Noise = item.Noise;
            ModeIndex = Math.Max(0, UsqueCore.Modes.ToList().IndexOf(item.Mode ?? UsqueCore.ModeWireGuard));
            PortText = item.Port.ToString();
            EndpointText = item.Endpoint;
            DeviceText = IsRegistered ? string.Format(AppText.WarpDevice, item.AddressV4) : AppText.WarpNotRegistered;
            RefreshState();
        }
        finally
        {
            _loading = false;
        }
    }

    private void RefreshState()
    {
        IsRunning = WarpProxyManager.Instance.IsRunning;
        StateText = IsRunning ? AppText.WarpRunning : AppText.WarpStopped;
        RefreshRulesHint();
    }

    /// <summary>WARP running with no "+warp" rule: nothing goes through it, say so.</summary>
    private void RefreshRulesHint()
    {
        NoRulesHint = IsRunning && !WarpManager.HasWarpRules(_config);
    }

    private async Task RunBusy(Func<Task> action)
    {
        IsBusy = true;
        try
        {
            await action();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private Task RegisterAsync() => RunBusy(async () =>
    {
        ProgressText = AppText.WarpRegistering;
        var (ok, message) = await Task.Run(() => WarpManager.RegisterAsync(_config));
        ProgressText = message;
        Refresh();
        if (ok && (_config.WarpItem.Enabled || WarpProxyManager.Instance.IsRunning))
        {
            await StartCore();
        }
    });

    private Task StartAsync() => RunBusy(StartCore);

    private async Task StartCore()
    {
        var (_, message) = await WarpProxyManager.Instance.StartAsync();
        ProgressText = message;
        Refresh();
        // +warp rules point at the proxy only while it runs.
        AppEvents.CoreReloadRequested.Publish();
    }

    private Task StopAsync() => RunBusy(async () =>
    {
        await WarpProxyManager.Instance.StopAsync();
        ProgressText = string.Empty;
        RefreshState();
        AppEvents.CoreReloadRequested.Publish();
    });

    private Task TestAsync() => RunBusy(async () =>
    {
        if (!WarpProxyManager.Instance.IsRunning)
        {
            var (ok, msg) = await WarpProxyManager.Instance.StartAsync();
            RefreshState();
            if (!ok)
            {
                ProgressText = msg;
                return;
            }
            AppEvents.CoreReloadRequested.Publish();
        }
        ProgressText = AppText.WarpTesting;
        var r = await WarpProxyManager.Instance.TestAsync();
        ProgressText = !r.Ok
            ? string.Format(AppText.WarpTestFailed, r.Error)
            : r.WarpOn
                ? string.Format(AppText.WarpTestOk, r.Colo, r.Location, r.Ms)
                : AppText.WarpTestNotWarp;
    });

    private Task ApplyPortAsync() => RunBusy(async () =>
    {
        if (!int.TryParse(PortText.Trim(), out var port) || port is < 1024 or > 65535)
        {
            ProgressText = "1024–65535";
            return;
        }
        if (port == _config.WarpItem.Port)
        {
            return;
        }
        _config.WarpItem.Port = port;
        await ConfigHandler.SaveConfig(_config);
        await RestartIfRunning();
        Refresh();
    });

    private Task ApplyEndpointAsync() => RunBusy(async () =>
    {
        var endpoint = EndpointText.Trim();
        if (!WarpManager.IsValidEndpoint(endpoint))
        {
            ProgressText = AppText.WarpEndpointInvalid;
            return;
        }
        if (endpoint == _config.WarpItem.Endpoint)
        {
            return;
        }
        _config.WarpItem.Endpoint = endpoint;
        await ConfigHandler.SaveConfig(_config);
        await RestartIfRunning();
        Refresh();
    });

    private async Task RestartIfRunning()
    {
        if (!WarpProxyManager.Instance.IsRunning)
        {
            return;
        }
        var (_, msg) = await WarpProxyManager.Instance.StartAsync();
        ProgressText = msg;
        RefreshState();
        // The port may have changed.
        AppEvents.CoreReloadRequested.Publish();
    }
}
