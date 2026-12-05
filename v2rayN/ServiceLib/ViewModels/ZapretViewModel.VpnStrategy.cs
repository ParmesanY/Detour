namespace ServiceLib.ViewModels;

/// <summary>zapret page: fragmentation strategies for the VPN connection and the server diagnosis.</summary>
public partial class ZapretViewModel
{
    /// <summary>"" = off, otherwise a <see cref="VpnStrategy.Name"/>; the value shows the description.</summary>
    public List<KeyValuePair<string, string>> VpnStrategies { get; } =
    [
        new("", AppText.VpnStrategyOff),
        .. VpnStrategyManager.Strategies.Select(s => new KeyValuePair<string, string>(s.Name, $"{s.Name} — {s.Description}")),
    ];

    public List<KeyValuePair<string, string>> FinalmaskModes { get; } =
    [
        new(FinalmaskHelper.ModeAuto, AppText.FinalmaskModeAuto),
        new(FinalmaskHelper.ModeOverride, AppText.FinalmaskModeOverride),
        new(FinalmaskHelper.ModeStrip, AppText.FinalmaskModeStrip),
    ];

    public List<KeyValuePair<string, string>> FinalmaskPresets { get; } =
    [
        new(FinalmaskHelper.PresetOff, AppText.FinalmaskPresetOff),
        new(FinalmaskHelper.PresetTlsMild, AppText.FinalmaskPresetTlsMild),
        new(FinalmaskHelper.PresetTlsFine, AppText.FinalmaskPresetTlsFine),
        new(FinalmaskHelper.PresetTlsTiny, AppText.FinalmaskPresetTlsTiny),
        new(FinalmaskHelper.PresetWgNoise, AppText.FinalmaskPresetWgNoise),
    ];

    [Reactive] public partial string VpnStrategy { get; set; } = string.Empty;
    [Reactive] public partial string FinalmaskMode { get; set; } = FinalmaskHelper.ModeAuto;
    [Reactive] public partial string FinalmaskPreset { get; set; } = FinalmaskHelper.PresetOff;
    [Reactive] public partial bool AutoDisableVpnOnFinalmask { get; set; } = true;
    [Reactive] public partial string FinalmaskWarning { get; set; } = string.Empty;
    [Reactive] public partial bool HasFinalmaskWarning { get; set; }
    [Reactive] public partial bool IsDiagnosing { get; set; }
    [Reactive] public partial string VpnDiagStatus { get; set; } = string.Empty;
    [Reactive] public partial string VpnDiagText { get; set; } = string.Empty;
    [Reactive] public partial string VpnDiagDetails { get; set; } = string.Empty;

    public ReactiveCommand<RxVoid, RxVoid> PickVpnStrategyCmd { get; private set; } = null!;

    private bool _settingStrategy;

    private void InitVpnStrategy()
    {
        // Fragmentation turned on by hand in the core settings (without a named strategy) shows as off here.
        VpnStrategy = VpnStrategyManager.Find(_config.ZapretItem.VpnStrategy)?.Name ?? string.Empty;
        FinalmaskMode = FinalmaskHelper.NormalizeMode(_config.ZapretItem.FinalmaskMode);
        FinalmaskPreset = FinalmaskHelper.NormalizePreset(_config.ZapretItem.FinalmaskPreset);
        AutoDisableVpnOnFinalmask = _config.ZapretItem.AutoDisableVpnOnFinalmask;

        this.WhenAnyValue(x => x.VpnStrategy).Skip(1).SubscribeAsync(async name =>
        {
            if (_settingStrategy || (name ?? "") == _config.ZapretItem.VpnStrategy)
            {
                return;
            }
            await ApplyVpnStrategyAsync(VpnStrategyManager.Find(name));
        });

        this.WhenAnyValue(x => x.FinalmaskMode).Skip(1).SubscribeAsync(async mode =>
        {
            var norm = FinalmaskHelper.NormalizeMode(mode);
            if (_loading || norm == FinalmaskHelper.NormalizeMode(_config.ZapretItem.FinalmaskMode))
            {
                return;
            }
            _config.ZapretItem.FinalmaskMode = norm;
            await ApplyFinalmaskSettingsAsync();
        });

        this.WhenAnyValue(x => x.FinalmaskPreset).Skip(1).SubscribeAsync(async preset =>
        {
            var norm = FinalmaskHelper.NormalizePreset(preset);
            if (_loading || norm == FinalmaskHelper.NormalizePreset(_config.ZapretItem.FinalmaskPreset))
            {
                return;
            }
            _config.ZapretItem.FinalmaskPreset = norm;
            await ApplyFinalmaskSettingsAsync();
        });

        this.WhenAnyValue(x => x.AutoDisableVpnOnFinalmask).Skip(1).SubscribeAsync(async enabled =>
        {
            if (_loading || enabled == _config.ZapretItem.AutoDisableVpnOnFinalmask)
            {
                return;
            }
            _config.ZapretItem.AutoDisableVpnOnFinalmask = enabled;
            await ConfigHandler.SaveConfig(_config);
            if (ZapretManager.Instance.IsRunning)
            {
                await ZapretManager.Instance.StartAsync();
            }
            await RefreshFinalmaskWarningAsync();
        });

        VpnStrategyManager.ConflictStateChanged += () => _ = RefreshFinalmaskWarningAsync();
        PickVpnStrategyCmd = ReactiveCommand.CreateFromTask(PickVpnStrategyAsync, this.WhenAnyValue(x => x.IsDiagnosing).Select(d => !d));
        _ = RefreshFinalmaskWarningAsync();
    }

    private async Task ApplyFinalmaskSettingsAsync()
    {
        await ConfigHandler.SaveConfig(_config);
        AppEvents.CoreReloadRequested.Publish();
        if (ZapretManager.Instance.IsRunning && VpnStrategyManager.Find(_config.ZapretItem.VpnStrategy) is { UsesWinws: true })
        {
            await ZapretManager.Instance.StartAsync();
        }
        await RefreshFinalmaskWarningAsync();
    }

    private async Task RefreshFinalmaskWarningAsync()
    {
        try
        {
            var info = await VpnStrategyManager.ActiveServerFinalmaskInfoAsync(_config);
            var usesWinws = VpnStrategyManager.Find(_config.ZapretItem.VpnStrategy) is { UsesWinws: true };
            string msg;
            if (info.HasFragment && usesWinws)
            {
                msg = _config.ZapretItem.AutoDisableVpnOnFinalmask
                    ? string.Format(AppText.FinalmaskZapretAutoSkippedNotice, info.ServerName)
                    : string.Format(AppText.FinalmaskZapretActiveConflictWarning, info.ServerName);
            }
            else if (info.FromProvider && FinalmaskHelper.NormalizeMode(_config.ZapretItem.FinalmaskMode) != FinalmaskHelper.ModeStrip)
            {
                msg = string.Format(AppText.FinalmaskProviderDetectedInfo, info.ServerName);
            }
            else
            {
                msg = string.Empty;
            }
            FinalmaskWarning = msg;
            HasFinalmaskWarning = msg.IsNotEmpty();
        }
        catch
        {
            // non-fatal UI status refresh
        }
    }

    private async Task ApplyVpnStrategyAsync(VpnStrategy? strategy)
    {
        var wasWinws = VpnStrategyManager.Find(_config.ZapretItem.VpnStrategy) is { UsesWinws: true };
        VpnStrategyManager.Apply(_config, strategy);
        if (strategy is { UsesTransport: true })
        {
            await VpnStrategyManager.ApplyToServerAsync(_config, strategy);
        }
        await ConfigHandler.SaveConfig(_config);
        AppEvents.CoreReloadRequested.Publish();
        // winws strategies live in zapret's arguments: restart it with (or without) the VPN section.
        if ((wasWinws || strategy is { UsesWinws: true }) && ZapretManager.Instance.IsRunning)
        {
            await ZapretManager.Instance.StartAsync();
        }
        await RefreshFinalmaskWarningAsync();
        if (strategy is { UsesWinws: true } && HasFinalmaskWarning)
        {
            NoticeManager.Instance.Enqueue(FinalmaskWarning);
        }
    }

    private async Task PickVpnStrategyAsync()
    {
        IsDiagnosing = true;
        VpnDiagText = string.Empty;
        VpnDiagDetails = string.Empty;
        try
        {
            var progress = new Progress<string>(s => VpnDiagStatus = s);
            var report = await Task.Run(() => VpnStrategyManager.DiagnoseAsync(_config, progress));
            VpnDiagText = report.Text;
            VpnDiagDetails = string.Join(Environment.NewLine, report.Results.Select(r => string.Format(AppText.VpnStrategyResultLine,
                r.Strategy?.Name ?? AppText.VpnStrategyOff,
                r.Works ? string.Format(AppText.VpnStrategyOk, r.DelayMs)
                : r.Handshake ? (r.FrozenAtBytes > 0 ? string.Format(AppText.VpnStrategyFreezeAt, r.FrozenAtBytes / 1024) : AppText.VpnStrategyFreeze)
                : AppText.VpnStrategyFail)));
            if (report.Best != null)
            {
                _settingStrategy = true;
                VpnStrategy = report.Best.Name;
                _settingStrategy = false;
                await ApplyVpnStrategyAsync(report.Best);
            }
        }
        finally
        {
            VpnDiagStatus = string.Empty;
            IsDiagnosing = false;
        }
    }
}
