namespace ServiceLib.Manager;

/// <summary>
/// Core process processing class
/// </summary>
public class CoreManager
{
    private static readonly Lazy<CoreManager> _instance = new(() => new());
    public static CoreManager Instance => _instance.Value;
    private Config _config;

    [SupportedOSPlatform("windows")]
    private WindowsJobService? _processJob;

    private ProcessService? _processService;
    private ProcessService? _processPreService;
    private volatile bool _startupComplete;
    internal bool StartupComplete => _startupComplete;
    internal volatile ConnectionProgress? Progress;
    private readonly SemaphoreSlim _coreGate = new(1, 1);
    private CancellationTokenSource? _recoveryStop;
    private Task? _recoveryTask;
    private CancellationTokenSource? _balanceStop;
    private Task? _balanceTask;
    private volatile ServiceBalancer? _activeBalance;
    private readonly ServiceBalancer.History _recent = new();
    internal CheckSession Checks { get; } = new();
    internal AppSessions Apps { get; }
    public CoreManager() => Apps = new(SwitchPause.Instance, Checks);
    private volatile bool _connected = true;
    internal bool ChecksConnected => _connected;
    private readonly CoreRouteWatch _routeWatch = new();
    private volatile HashSet<int> _ownServiceServerPorts = [];

    /// <summary>Local SOCKS ports held by our own running core for custom rule servers.</summary>
    public IReadOnlySet<int> OwnServiceServerPorts => _ownServiceServerPorts;

    /// <summary>
    /// A core was started and has exited without <see cref="CoreStop" /> being called
    /// (crash or kill). Used by the kill switch.
    /// </summary>
    public bool HasCoreDied => Exited(ref _processService) || Exited(ref _processPreService);

    private static bool Exited(ref ProcessService? slot)
    {
        var owner = Volatile.Read(ref slot);
        try { return owner is { HasExited: true } && owner == Volatile.Read(ref slot); }
        catch (InvalidOperationException) when (owner != Volatile.Read(ref slot)) { return false; }
    }
    private bool _linuxSudo = false;
    private Func<bool, string, Task>? _updateFunc;
    private const string _tag = "CoreHandler";

    public async Task Init(Config config, Func<bool, string, Task> updateFunc)
    {
        _config = config;
        // Core output only lived in the Log page and was gone once the app closed; keep a copy on disk.
        _updateFunc = async (notify, msg) =>
        {
            CoreLog.Append(msg);
            ServiceProbe.ObserveAccess(msg);
            _activeBalance?.ObserveAccess(msg);
            if (_routeWatch.Observe(DateTime.UtcNow, msg))
            {
                Logging.SaveLog($"{_tag}: core lost route/default interface, requesting recovery reconnect");
                NetworkResumeManager.Instance.NotifyRouteLost();
            }
            await updateFunc(notify, msg);
        };

        //Copy the bin folder to the storage location (for init)
        if (Environment.GetEnvironmentVariable(Global.LocalAppData) == "1")
        {
            var fromPath = Utils.GetBaseDirectory("bin");
            var toPath = Utils.GetBinPath("");
            if (fromPath != toPath)
            {
                FileUtils.CopyDirectory(fromPath, toPath, true, false);
            }
        }

        if (Utils.IsNonWindows())
        {
            var coreInfo = CoreInfoManager.Instance.GetCoreInfo();
            foreach (var it in coreInfo)
            {
                if (it.CoreType == ECoreType.v2rayN)
                {
                    if (Utils.UpgradeAppExists(out var upgradeFileName))
                    {
                        await Utils.SetLinuxChmod(upgradeFileName);
                    }
                    continue;
                }

                foreach (var name in it.CoreExes)
                {
                    var exe = Utils.GetBinPath(Utils.GetExeName(name), it.CoreType.ToString());
                    if (File.Exists(exe))
                    {
                        await Utils.SetLinuxChmod(exe);
                    }
                }
            }
        }
    }

    // A standalone custom profile supplies its own DNS. Generated configs and
    // the TUN pre-core can depend on DirectDns.CoreEndpoint during generation.
    public static bool NeedsDnsBeforeStart(CoreConfigContext main, CoreConfigContext? pre)
        => main.Node.ConfigType != EConfigType.Custom || main.IsTunEnabled || pre != null;

    private static async Task<bool> ProbeDnsAsync(bool background)
    {
        using var probe = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        try
        {
            return await DirectDns.ProbeCoreAsync(false, probe.Token);
        }
        catch (OperationCanceledException) when (probe.IsCancellationRequested)
        {
            // Keep the last known endpoint.
        }
        catch (Exception ex) when (background)
        {
            Logging.SaveLog("Core DNS probe", ex);
        }
        return false;
    }

    /// <param name="mainContext">Resolved main context (with pre-socks ports already merged if applicable).</param>
    /// <param name="preContext">Optional pre-socks context passed to <see cref="CoreStartPreService"/>.</param>
    public Task LoadCore(CoreConfigContext? mainContext, CoreConfigContext? preContext)
        => TryLoadCore(mainContext, preContext, null);

    internal async Task<bool> TryLoadCore(CoreConfigContext? mainContext, CoreConfigContext? preContext, Func<bool>? canApply, bool networkRecovery = false,
        ServerTrial.Change? trial = null)
    {
        await _coreGate.WaitAsync();
        try
        {
            if (canApply?.Invoke() == false) return false;
            // A full reload can replace config.json before it stops the previous processes.
            await StopRecoveryAsync();
            if (canApply?.Invoke() == false) return false;
            if (trial != null && !await trial.CommitAsync(_config)) return false;
            if (!networkRecovery) NetworkResumeManager.Instance.CancelPending();
            await StopBalanceAsync();
            await LoadCoreLocked(mainContext, preContext, networkRecovery);
            return true;
        }
        catch
        {
            if (Progress != null && trial is not { Applied: false }) Progress.Phase = ConnectionProgress.Stage.Failed;
            throw;
        }
        finally
        {
            _coreGate.Release();
        }
    }

    private async Task LoadCoreLocked(CoreConfigContext? mainContext, CoreConfigContext? preContext, bool networkRecovery)
    {
        Apps.Reset(disconnect: !_config.TunModeItem.EnableTun);
        if (mainContext == null)
        {
            Progress = new(_config.IndexId) { Phase = ConnectionProgress.Stage.Failed };
            await UpdateFunc(false, ResUI.CheckServerSettings);
            return;
        }

        var node = mainContext.Node;
        var profile = node.ConfigType == EConfigType.Custom ? node.IndexId : _config.IndexId;
        var network = NetworkResumeManager.Instance.NetworkGeneration;
        var progress = new ConnectionProgress(profile) { Tun = mainContext.IsTunEnabled || preContext?.IsTunEnabled == true };
        Progress = progress;
        var loadTimer = Stopwatch.StartNew();
        var fileName = Utils.GetBinConfigPath(Global.CoreConfigFileName);
        var probeDns = !networkRecovery || NetworkResumeManager.MayProbe(_config);
        if (probeDns && NeedsDnsBeforeStart(mainContext, preContext))
        {
            progress.Phase = ConnectionProgress.Stage.Dns;
            progress.CoreDns = await ProbeDnsAsync(background: false);
        }
        else if (probeDns)
        {
            _ = ProbeDnsAsync(background: true);
        }
        var dnsWait = loadTimer.ElapsedMilliseconds;
        progress.Phase = ConnectionProgress.Stage.Preparing;
        var result = await CoreConfigHandler.GenerateClientConfig(mainContext, fileName);
        if (result.Success != true)
        {
            progress.Phase = ConnectionProgress.Stage.Failed;
            await UpdateFunc(true, result.Msg);
            return;
        }
        // Behind the TUN pre-core nothing but the pre-core needs a custom config's local ports: lock them
        // with the session credentials the pre-core logs in with (open, any program can learn the server).
        if (node.ConfigType == EConfigType.Custom && preContext?.Node is { Username.Length: > 0 })
        {
            var json = await File.ReadAllTextAsync(fileName);
            var locked = LocalProxyGuard.LockCustomInbounds(json);
            if (!ReferenceEquals(locked, json))
            {
                await File.WriteAllTextAsync(fileName, locked);
            }
        }

        await UpdateFunc(false, $"{node.GetSummary()}");
        await UpdateFunc(false, $"{Utils.GetRuntimeInfo()}");
        await UpdateFunc(false, string.Format(ResUI.StartService, DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss")));
        var stopStart = loadTimer.ElapsedMilliseconds;
        progress.Phase = ConnectionProgress.Stage.Port;
        await StopProcessesAsync();
        await Task.Delay(100);

        if (Utils.IsWindows() && (mainContext?.IsTunEnabled == true || preContext?.IsTunEnabled == true))
        {
            await Task.Delay(100);
            await WindowsUtils.RemoveTunDevice();
        }

        // Another client (an old build started by its autorun, Throne, plain v2rayN…) on the same
        // local port: our core can't bind it, the TUN would then feed the other app's proxy, and
        // every reload repeats that. Say who holds the port instead.
        var port = preContext?.Node?.Port > 0 ? preContext.Node.Port : _config.Inbound?.FirstOrDefault()?.LocalPort ?? 0;
        if (Utils.IsWindows() && port > 0)
        {
            string? holder = null;
            for (var i = 0; i < 10 && (holder = PortOwner.ForeignListener(port)) != null; i++)
            {
                await Task.Delay(200);
            }
            if (holder != null)
            {
                progress.Phase = ConnectionProgress.Stage.Busy;
                await UpdateFunc(true, string.Format(AppText.CorePortBusy, port, holder));
                return;
            }
        }

        ServiceBalancer? balance = null;
        if (node.ConfigType == EConfigType.Custom && AppManager.Instance.GetCoreType(node, node.ConfigType) == ECoreType.Xray)
        {
            // Only augment the generated copy, after the normal TUN credentials have been applied.
            var json = await File.ReadAllTextAsync(fileName);
            JsonObject? root = null;
            try
            {
                root = JsonNode.Parse(json, documentOptions: new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;
                if (root != null) balance = ServiceBalancer.Attach(root, out progress.EmptyBlockedPool);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or SocketException or ArgumentException)
            {
                Logging.SaveLog($"{_tag}: service probes disabled ({ex.GetType().Name})");
            }
            if (balance != null)
            {
                // Hash before adding the random local control port and credentials to the generated file.
                var revision = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
                _recent.Bind(balance.Groups, profile, network, revision);
                progress.Groups = balance.Groups;
                await File.WriteAllTextAsync(fileName, root!.ToJsonString());
            }
        }

        _ownServiceServerPorts = [.. mainContext.CustomRuleServers.Keys];
        var launch = loadTimer.ElapsedMilliseconds;
        await CoreStart(mainContext);
        var mainReady = await WaitForProxyPort(mainContext, preContext, progress);
        if (!mainReady && preContext?.IsTunEnabled == true && _processService is null or { HasExited: true })
        {
            progress.Phase = ConnectionProgress.Stage.PortFailed;
            Logging.SaveLog("LoadCore: main core exited before proxy port became ready; skipping TUN pre-core");
            return;
        }
        if (preContext?.IsTunEnabled == true && mainReady && port > 0)
        {
            progress.Phase = ConnectionProgress.Stage.Tun;
        }
        var preLaunch = loadTimer.ElapsedMilliseconds;
        await CoreStartPreService(preContext);
        _startupComplete = mainReady && _processService != null && (preContext == null || _processPreService != null);
        progress.Phase = !mainReady ? ConnectionProgress.Stage.PortFailed
            : _startupComplete ? ConnectionProgress.Stage.Checking : ConnectionProgress.Stage.Failed;
        var preStarted = loadTimer.ElapsedMilliseconds;

        if (mainReady && _processService is { HasExited: false } owner)
        {
            if (_startupComplete) Checks.Record(CheckEvent.Started);
            if (progress.EmptyBlockedPool) Checks.Record(CheckEvent.Empty);
            StartBalance(balance, owner);
            if (Utils.IsWindows() && XrayRecovery.Supports(mainContext, preContext)
                && _processPreService is { HasExited: false } tun)
            {
                var ports = mainContext.CustomRuleServers.Keys.Append(port).Append(balance?.Port ?? 0)
                    .Where(p => p > 0).Distinct().ToArray();
                var recovery = new XrayRecovery(profile, network, TunNames.Singbox(_config), port, ports);
                _recoveryStop = new();
                _recoveryTask = RecoverXrayAsync(recovery, owner, tun, balance, fileName,
                    node.ConfigType != EConfigType.Custom || node.DisplayLog, _recoveryStop.Token);
            }
        }

        // Rules with a server list ("= A; B"): live switching through the sing-box selector.
        var listContext = preContext?.RunCoreType == ECoreType.sing_box ? preContext : mainContext;
        RuleServerFailover.Instance.Start(listContext.RuleServerSelectors, listContext.RuleServerNames);
        ZapretWatchdog.Instance.Selectors = listContext.ZapretSelectors;

        AppManager.Instance.RunningCoreType = preContext?.RunCoreType ?? mainContext.RunCoreType;

        // Routing now matches the connection rules; bring zapret lists and winws in line.
        var zapretMsg = await ConnectionRulesManager.Instance.SyncZapretAsync(AppManager.Instance.Config);
        Logging.SaveLog($"Core startup (ms): DNS wait {dnsWait}, config {stopStart - dnsWait}, " +
            $"cleanup and ports {launch - stopStart}, main {preLaunch - launch}, pre-core {preStarted - preLaunch}, " +
            $"rule sync {loadTimer.ElapsedMilliseconds - preStarted}");
        if (zapretMsg.IsNotEmpty())
        {
            await UpdateFunc(false, $"zapret: {zapretMsg}");
        }

        if (_processService != null)
        {
            await UpdateFunc(true, $"{node.GetSummary()}");
        }
    }

    /// <summary>Runs a ready test config (e.g. a modified custom JSON) as a separate core process.</summary>
    public async Task<ProcessService?> RunTestConfigAsync(string json, ECoreType coreType)
    {
        var fileName = string.Format(Global.CoreSpeedtestConfigFileName, Utils.GetGuid(false));
        await File.WriteAllTextAsync(Utils.GetBinConfigPath(fileName), json);
        var coreInfo = CoreInfoManager.Instance.GetCoreInfo(coreType);
        return await RunProcess(coreInfo, fileName, true, false);
    }

    public Task<ProcessService?> LoadCoreConfigSpeedtest(List<ServerTestItem> selecteds)
        => LoadCoreConfigSpeedtest(selecteds, string.Format(Global.CoreSpeedtestConfigFileName, Utils.GetGuid(false)));

    internal async Task<ProcessService?> LoadCoreConfigSpeedtest(List<ServerTestItem> selecteds, string fileName)
    {
        var coreType = selecteds.FirstOrDefault()?.CoreType == ECoreType.sing_box ? ECoreType.sing_box : ECoreType.Xray;
        var configPath = Utils.GetBinConfigPath(fileName);
        var result = await CoreConfigHandler.GenerateClientSpeedtestConfig(_config, configPath, selecteds, coreType);
        await UpdateFunc(false, result.Msg);
        if (result.Success != true)
        {
            return null;
        }

        await UpdateFunc(false, string.Format(ResUI.StartService, DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss")));
        await UpdateFunc(false, configPath);

        var coreInfo = CoreInfoManager.Instance.GetCoreInfo(coreType);
        return await RunProcess(coreInfo, fileName, true, false);
    }

    /// <param name="configOverride">A modified copy of the settings (e.g. another fragmentation strategy) for this test only.</param>
    public async Task<ProcessService?> LoadCoreConfigSpeedtest(ServerTestItem testItem, Config? configOverride = null)
    {
        var node = await AppManager.Instance.GetProfileItem(testItem.IndexId);
        if (node is null)
        {
            return null;
        }

        var fileName = string.Format(Global.CoreSpeedtestConfigFileName, Utils.GetGuid(false));
        var configPath = Utils.GetBinConfigPath(fileName);
        var config = configOverride ?? _config;
        var (context, _) = await CoreConfigContextBuilder.Build(config, node);
        var result = await CoreConfigHandler.GenerateClientSpeedtestConfig(config, context, testItem, configPath);
        if (result.Success != true)
        {
            return null;
        }

        var coreType = context.RunCoreType;
        var coreInfo = CoreInfoManager.Instance.GetCoreInfo(coreType);
        return await RunProcess(coreInfo, fileName, true, false);
    }

    public async Task CoreStop()
    {
        await _coreGate.WaitAsync();
        try
        {
            await StopRecoveryAsync();
            Progress = null;
            Apps.Reset();
            await StopProcessesAsync();
        }
        finally
        {
            _coreGate.Release();
        }
    }

    internal void SetChecksConnected(bool connected)
    {
        if (_connected == connected) return;
        _connected = connected;
        NetworkResumeManager.Instance.CancelPending();
        if (!connected) Apps.Reset(disconnect: true);
        if (!connected && Progress != null) Checks.Record(CheckEvent.Disconnected);
        RefreshCheckPolicy();
    }

    internal void OnCheckNetworkChange(CheckEvent? reason)
    {
        if (reason.HasValue)
        {
            Checks.Record(reason.Value);
            Apps.Reset();
        }
        if (Progress is { Phase: ConnectionProgress.Stage.Checking } progress)
        {
            progress.CoreDns = null;
            progress.Times = new();
            if (!reason.HasValue && _connected && progress.SocksPort > 0 && !HasCoreDied)
                _ = CheckLocalPortAsync(progress.SocksPort, progress.Times);
        }
        RefreshCheckPolicy();
    }

    private static async Task CheckLocalPortAsync(int port, ConnectionProgress.Timing timing)
    {
        using var limit = new CancellationTokenSource(Global.LocalFetch);
        if (await WaitForSocksPortAsync(port, limit.Token)) timing.Port();
    }

    internal void RefreshCheckPolicy()
    {
        lock (Checks)
        {
            if (_activeBalance is not { } balance) return;
            var paused = !_connected || NetworkResumeManager.Instance.IsRecovering || KillSwitchManager.Instance.IsEngaged;
            var pause = SwitchPause.Instance.Current;
            foreach (var group in balance.Groups)
            {
                group.Timing = Progress?.Times;
                group.Configure(_config.ServiceChecks, paused, pause.Holds(group.Scope));
            }
        }
    }

    internal bool CanCheck(ConnectionProgress progress)
        => _connected && Progress == progress && progress.Profile == _config.IndexId
            && progress.Phase == ConnectionProgress.Stage.Checking && _activeBalance?.Groups == progress.Groups
            && !HasCoreDied && !KillSwitchManager.Instance.IsEngaged && !NetworkResumeManager.Instance.IsRecovering;

    internal void RequestCheck(ServiceBalancer.Group? individual = null)
    {
        var progress = Progress;
        if (progress == null || !CanCheck(progress)) return;
        foreach (var group in progress.Groups)
            if (individual == null || group == individual) group.RequestRetry(individual != null);
    }

    internal bool RequestAppCheck(ServiceBalancer.Group group, AppSessions.Row row, bool recover, SwitchPause.State pause,
        string? service = null)
    {
        if (Progress is not { Tun: true } progress || !CanCheck(progress) || !progress.Groups.Contains(group)) return false;
        var network = NetworkResumeManager.Instance.NetworkGeneration;
        var revision = _config.RecoveryRevision;
        bool media = service != null && row.HasService(service, group.Scope, true);
        AppSessions.Action Plan() => Apps.Read().Plan(row.Number, group.Scope, pause, row.Owners, service, media);
        if (service != null && (pause != SwitchPause.Instance.Current || Plan() == AppSessions.Action.None)) return false;
        bool CanSwitch() => CanCheck(progress) && network == NetworkResumeManager.Instance.NetworkGeneration
            && revision == _config.RecoveryRevision && pause == SwitchPause.Instance.Current
            && Plan() == AppSessions.Action.Recover;
        return group.RequestRetry(true, new(row.Number, recover && CanSwitch() ? CanSwitch : null, service, media));
    }

    private void StartBalance(ServiceBalancer? balance, ProcessService owner)
    {
        if (balance == null) return;
        foreach (var group in balance.Groups) group.Session = Checks;
        _activeBalance = balance;
        RefreshCheckPolicy();
        _balanceStop = new();
        _balanceTask = balance.MonitorAsync(
            () => !owner.HasExited && (!Utils.IsWindows() || PortOwner.ListenerPid(balance.Port) == owner.Id),
            message => Logging.SaveLog($"{_tag}: {message}"), _balanceStop.Token);
    }

    private async Task StopBalanceAsync()
    {
        _activeBalance = null;
        if (_balanceStop != null)
        {
            _balanceStop.Cancel();
            try
            {
                if (_balanceTask != null) await _balanceTask;
            }
            catch (Exception ex)
            {
                Logging.SaveLog($"{_tag}: stopping service probes ({ex.GetType().Name})");
            }
            _balanceStop.Dispose();
            _balanceStop = null;
            _balanceTask = null;
        }
    }

    private async Task StopRecoveryAsync()
    {
        if (_recoveryStop == null) return;
        _recoveryStop.Cancel();
        if (_recoveryTask != null) await _recoveryTask;
        _recoveryStop.Dispose();
        _recoveryStop = null;
        _recoveryTask = null;
    }

    private async Task RecoverXrayAsync(XrayRecovery recovery, ProcessService main, ProcessService tun,
        ServiceBalancer? balance, string file, bool displayLog, CancellationToken token)
    {
        var previous = Progress!;
        try
        {
            byte[] fingerprint;
            using (var input = File.OpenRead(file)) fingerprint = SHA256.HashData(input);
            async Task OnCrash()
            {
                // Keep the dead process visible to Kill Switch until the replacement owns the ports.
                _startupComplete = false;
                previous.Phase = ConnectionProgress.Stage.Recovering;
                Apps.Reset();
                Checks.Record(CheckEvent.Restarting);
                FailoverManager.Instance.NotifyReloaded();
                ServiceJournal.Instance.CoreReloaded();
                SiteAutoFixManager.Instance.NotifyCoreReloaded();
                await StopBalanceAsync();
            }
            async Task<ProcessService?> Restart()
            {
                using var input = File.OpenRead(file);
                if (!SHA256.HashData(input).SequenceEqual(fingerprint)) return null;
                token.ThrowIfCancellationRequested();
                var core = CoreInfoManager.Instance.GetCoreInfo(ECoreType.Xray);
                return await RunProcess(core, Global.CoreConfigFileName, displayLog, true);
            }

            var next = await recovery.WatchAsync(_config, main, tun, OnCrash, Restart, token);
            if (next == null)
            {
                previous.Phase = recovery.PortBusy ? ConnectionProgress.Stage.Busy : ConnectionProgress.Stage.RecoveryFailed;
                Checks.Record(CheckEvent.RestartFailed);
                Logging.SaveLog("Xray exited, no replacement started");
                return;
            }
            Interlocked.Exchange(ref _processService, next);
            main.Dispose();
            _startupComplete = true;
            balance?.ResetAfterRestart();
            var progress = new ConnectionProgress(previous.Profile)
            {
                Phase = ConnectionProgress.Stage.Checking, PortReady = true, Restarted = true, CoreDns = previous.CoreDns,
                EmptyBlockedPool = previous.EmptyBlockedPool, Groups = previous.Groups, SocksPort = previous.SocksPort, Tun = previous.Tun
            };
            Progress = progress;
            Checks.Record(CheckEvent.Restarted);
            StartBalance(balance, next);
            if (balance == null && !progress.EmptyBlockedPool) _ = CheckRestartAsync(progress);
            Logging.SaveLog("Xray restarted once, SOCKS ready, TUN process unchanged");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (previous.Phase == ConnectionProgress.Stage.Recovering)
            {
                previous.Phase = ConnectionProgress.Stage.RecoveryFailed;
                Checks.Record(CheckEvent.RestartFailed);
            }
            Logging.SaveLog($"Xray recovery failed ({ex.GetType().Name})");
        }
    }

    private static async Task CheckRestartAsync(ConnectionProgress progress)
    {
        var timing = progress.Times;
        try { progress.Availability(await ConnectionHandler.RunAvailabilityCheck(), timing); }
        catch (Exception) { timing.Result = ConnectionProgress.Evidence.NoReply; }
    }

    private async Task StopProcessesAsync()
    {
        _startupComplete = false;
        ZapretWatchdog.Instance.Selectors = null;
        await StopBalanceAsync();
        RuleServerFailover.Instance.Stop();
        try
        {
            if (_linuxSudo)
            {
                await CoreAdminManager.Instance.KillProcessAsLinuxSudo();
                _linuxSudo = false;
            }

            _routeWatch.Reset();

            // Stop the TUN pre-core before the main proxy core so active connections do not flood
            // the stopped local SOCKS ports with "connection refused" during every reload or exit.
            // Detach before stopping so a deliberate stop is not reported as a crash.
            if (Interlocked.Exchange(ref _processPreService, null) is { } pre)
            {
                await pre.StopAsync();
                pre.Dispose();
            }

            if (Interlocked.Exchange(ref _processService, null) is { } main)
            {
                await main.StopAsync();
                main.Dispose();
            }

            _ownServiceServerPorts = [];
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    #region Private

    private async Task CoreStart(CoreConfigContext context)
    {
        var node = context.Node;
        var coreType = AppManager.Instance.GetCoreType(node, node.ConfigType);
        var coreInfo = CoreInfoManager.Instance.GetCoreInfo(coreType);

        var displayLog = node.ConfigType != EConfigType.Custom || node.DisplayLog;
        var proc = await RunProcess(coreInfo, Global.CoreConfigFileName, displayLog, true, context.IsTunEnabled);
        if (proc is null)
        {
            return;
        }
        _processService = proc;
    }

    private async Task CoreStartPreService(CoreConfigContext? preContext)
    {
        if (_processService is { HasExited: false } && preContext != null)
        {
            var preCoreType = preContext?.Node?.CoreType ?? ECoreType.sing_box;
            var fileName = Utils.GetBinConfigPath(Global.CorePreConfigFileName);
            var result = await CoreConfigHandler.GenerateClientConfig(preContext, fileName);
            if (result.Success)
            {
                var coreInfo = CoreInfoManager.Instance.GetCoreInfo(preCoreType);
                var proc = await RunProcess(coreInfo, Global.CorePreConfigFileName, true, true, preContext.IsTunEnabled);
                if (proc is null)
                {
                    return;
                }
                _processPreService = proc;
            }
        }
    }

    private async Task UpdateFunc(bool notify, string msg)
    {
        await _updateFunc?.Invoke(notify, msg);
    }

    /// <summary>SOCKS5 greeting offering both no-auth (0x00) and username/password (0x02) so password-locked inbounds accept the probe cleanly.</summary>
    public static ReadOnlyMemory<byte> Socks5ProbeGreeting { get; } = new byte[] { 0x05, 0x02, 0x00, 0x02 };

    private static async Task<bool> WaitForProxyPort(CoreConfigContext mainContext, CoreConfigContext? preContext, ConnectionProgress progress)
    {
        if (preContext is null || !preContext.IsTunEnabled)
        {
            return true;
        }

        using var rootCts = new CancellationTokenSource(Global.LocalFetch);
        var rootToken = rootCts.Token;

        var mainPort = preContext.Node.Port;
        progress.SocksPort = mainPort;
        var timing = progress.Times;
        var extraPorts = mainContext.CustomRuleServers.Keys
            .Where(p => p > 0 && p != mainPort)
            .Distinct()
            .ToList();

        var mainReady = await WaitForSocksPortAsync(mainPort, rootToken);
        if (mainReady && mainPort > 0) timing.Port();
        if (extraPorts.Count > 0 && !rootToken.IsCancellationRequested)
        {
            await Task.WhenAll(extraPorts.Select(p => WaitForSocksPortAsync(p, rootToken)));
        }
        return mainReady;
    }

    public static async Task<bool> WaitForSocksPortAsync(int port, CancellationToken rootToken)
    {
        if (port <= 0)
        {
            return true;
        }
        var buf = new byte[2];

        while (!rootToken.IsCancellationRequested)
        {
            using var tcp = new TcpClient();
            using var attemptCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(rootToken, attemptCts.Token);
            var linkedToken = linkedCts.Token;
            try
            {
                await tcp.ConnectAsync(Global.Loopback, port, linkedToken);
                var stream = tcp.GetStream();

                await stream.WriteAsync(Socks5ProbeGreeting, linkedToken);

                await stream.ReadExactlyAsync(buf, linkedToken);
                // A server can select only a method we actually offered.
                if (buf[0] == 0x05 && buf[1] is 0x00 or 0x02)
                {
                    return true;
                }
            }
            catch (OperationCanceledException)
            {
                if (!rootToken.IsCancellationRequested)
                {
                    continue;
                }
                Logging.SaveLog($"WaitForProxyPort Timeout waiting for proxy port {port} to be ready.");
                return false;
            }
            catch (Exception ex) when (ex is SocketException or IOException)
            {
                // A starting core may refuse or close the first connection.
            }
            try
            {
                await Task.Delay(50, rootToken);
            }
            catch (OperationCanceledException) when (rootToken.IsCancellationRequested) { return false; }
        }
        return false;
    }

    /// <summary>
    /// Watches core log lines for fatal route loss ("missing default interface" or bursts of "no route to internet")
    /// and signals a throttled recovery reconnect. Pure logic for unit testing.
    /// </summary>
    public sealed class CoreRouteWatch
    {
        public static readonly TimeSpan BurstWindow = TimeSpan.FromSeconds(10);
        public static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(60);
        public const int NoRouteThreshold = 5;

        private readonly object _gate = new();
        private readonly Queue<DateTime> _noRouteTimes = new();
        private DateTime _lastTrigger = DateTime.MinValue;

        public void Reset()
        {
            lock (_gate)
            {
                _noRouteTimes.Clear();
            }
        }

        public bool Observe(DateTime nowUtc, string? line)
        {
            if (string.IsNullOrEmpty(line))
            {
                return false;
            }
            var missingInterface = line.Contains("missing default interface", StringComparison.OrdinalIgnoreCase);
            var noRoute = !missingInterface && line.Contains("no route to internet", StringComparison.OrdinalIgnoreCase);
            if (!missingInterface && !noRoute)
            {
                return false;
            }

            lock (_gate)
            {
                if (nowUtc - _lastTrigger < Cooldown)
                {
                    return false;
                }
                if (missingInterface)
                {
                    _noRouteTimes.Clear();
                    _lastTrigger = nowUtc;
                    return true;
                }
                _noRouteTimes.Enqueue(nowUtc);
                while (_noRouteTimes.Count > 0 && nowUtc - _noRouteTimes.Peek() > BurstWindow)
                {
                    _noRouteTimes.Dequeue();
                }
                if (_noRouteTimes.Count >= NoRouteThreshold)
                {
                    _noRouteTimes.Clear();
                    _lastTrigger = nowUtc;
                    return true;
                }
                return false;
            }
        }
    }
    #endregion Private

    #region Process

    /// <summary>
    ///     Decides whether a core launch must be elevated on non-Windows platforms.
    ///     The TUN state comes from the immutable <see cref="CoreConfigContext" /> snapshot that
    ///     generated the config, never from the live mutable config: the generated config and the
    ///     launch mode must always agree, even if TUN is toggled while a reload is in flight.
    /// </summary>
    public static bool ShouldRunAsSudo(bool isTunLaunch, ECoreType? coreType, bool isNonWindows)
    {
        return isTunLaunch
            && coreType is ECoreType.sing_box or ECoreType.mihomo or ECoreType.Xray
            && isNonWindows;
    }

    private async Task<ProcessService?> RunProcess(CoreInfo? coreInfo, string configPath, bool displayLog, bool mayNeedSudo, bool isTunLaunch = false)
    {
        var fileName = CoreInfoManager.Instance.GetCoreExecFile(coreInfo, out var msg);
        if (fileName.IsNullOrEmpty())
        {
            IntegrityCheck.Run(); // a core that was there is gone: tell the user it's likely the antivirus
        }
        // AmneziaWG servers: the same sing-box config, run by the fork that understands "amnezia".
        if (coreInfo?.CoreType == ECoreType.sing_box && AmneziaCore.ConfigNeedsIt(configPath))
        {
            var (amneziaExe, amneziaMsg) = await AmneziaCore.EnsureAsync(m => UpdateFunc(false, m));
            if (amneziaExe == null)
            {
                await UpdateFunc(true, amneziaMsg);
                return null;
            }
            fileName = amneziaExe;
        }
        if (fileName.IsNullOrEmpty())
        {
            await UpdateFunc(false, msg);
            return null;
        }

        try
        {
            if (mayNeedSudo
                && ShouldRunAsSudo(isTunLaunch, coreInfo.CoreType, Utils.IsNonWindows()))
            {
                _linuxSudo = true;
                await CoreAdminManager.Instance.Init(_config, _updateFunc);
                return await CoreAdminManager.Instance.RunProcessAsLinuxSudo(fileName, coreInfo, configPath);
            }

            return await RunProcessNormal(fileName, coreInfo, configPath, displayLog);
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            await UpdateFunc(mayNeedSudo, ex.Message);
            return null;
        }
    }

    private async Task<ProcessService?> RunProcessNormal(string fileName, CoreInfo? coreInfo, string configPath, bool displayLog)
    {
        var environmentVars = new Dictionary<string, string>();
        foreach (var kv in coreInfo.Environment)
        {
            environmentVars[kv.Key] = string.Format(kv.Value, coreInfo.AbsolutePath ? Utils.GetBinConfigPath(configPath).AppendQuotes() : configPath);
        }

        var procService = new ProcessService(
            fileName: fileName,
            arguments: string.Format(coreInfo.Arguments, coreInfo.AbsolutePath ? Utils.GetBinConfigPath(configPath).AppendQuotes() : configPath),
            workingDirectory: Utils.GetBinConfigPath(),
            displayLog: displayLog,
            redirectInput: false,
            environmentVars: environmentVars,
            updateFunc: _updateFunc
        );

        await procService.StartAsync();

        await Task.Delay(100);

        if (procService is null or { HasExited: true })
        {
            throw new Exception(ResUI.FailedToRunCore);
        }
        AddProcessJob(procService.Handle);

        return procService;
    }

    private void AddProcessJob(nint processHandle)
    {
        if (Utils.IsWindows())
        {
            _processJob ??= new();
            try
            {
                _processJob?.AddProcess(processHandle);
            }
            catch { }
        }
    }

    #endregion Process
}
