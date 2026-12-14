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
    private readonly CoreRouteWatch _routeWatch = new();
    private volatile HashSet<int> _ownServiceServerPorts = [];

    /// <summary>Local SOCKS ports held by our own running core for custom rule servers.</summary>
    public IReadOnlySet<int> OwnServiceServerPorts => _ownServiceServerPorts;

    /// <summary>
    /// A core was started and has exited without <see cref="CoreStop" /> being called
    /// (crash or kill). Used by the kill switch.
    /// </summary>
    public bool HasCoreDied =>
        _processService is { HasExited: true } || _processPreService is { HasExited: true };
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

    private static async Task ProbeDnsAsync(bool background)
    {
        using var probe = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        try
        {
            await DirectDns.EnsureProbedAsync(ct: probe.Token);
        }
        catch (OperationCanceledException) when (probe.IsCancellationRequested)
        {
            // Keep the last known endpoint.
        }
        catch (Exception ex) when (background)
        {
            Logging.SaveLog("Core DNS probe", ex);
        }
    }

    /// <param name="mainContext">Resolved main context (with pre-socks ports already merged if applicable).</param>
    /// <param name="preContext">Optional pre-socks context passed to <see cref="CoreStartPreService"/>.</param>
    public async Task LoadCore(CoreConfigContext? mainContext, CoreConfigContext? preContext)
    {
        if (mainContext == null)
        {
            await UpdateFunc(false, ResUI.CheckServerSettings);
            return;
        }

        var node = mainContext.Node;
        var fileName = Utils.GetBinConfigPath(Global.CoreConfigFileName);
        if (NeedsDnsBeforeStart(mainContext, preContext))
        {
            await ProbeDnsAsync(background: false);
        }
        else
        {
            _ = ProbeDnsAsync(background: true);
        }
        var result = await CoreConfigHandler.GenerateClientConfig(mainContext, fileName);
        if (result.Success != true)
        {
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
        await CoreStop();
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
                await UpdateFunc(true, string.Format(AppText.CorePortBusy, port, holder));
                return;
            }
        }

        _ownServiceServerPorts = [.. mainContext.CustomRuleServers.Keys];
        await CoreStart(mainContext);
        var mainReady = await WaitForProxyPort(mainContext, preContext);
        if (!mainReady && preContext?.IsTunEnabled == true && _processService is null or { HasExited: true })
        {
            Logging.SaveLog("LoadCore: main core exited before proxy port became ready; skipping TUN pre-core");
            return;
        }
        await CoreStartPreService(preContext);

        // Rules with a server list ("= A; B"): live switching through the sing-box selector.
        var listContext = preContext?.RunCoreType == ECoreType.sing_box ? preContext : mainContext;
        RuleServerFailover.Instance.Start(listContext.RuleServerSelectors, listContext.RuleServerNames);

        AppManager.Instance.RunningCoreType = preContext?.RunCoreType ?? mainContext.RunCoreType;

        // Routing now matches the connection rules; bring zapret lists and winws in line.
        var zapretMsg = await ConnectionRulesManager.Instance.SyncZapretAsync(AppManager.Instance.Config);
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

    public async Task<ProcessService?> LoadCoreConfigSpeedtest(List<ServerTestItem> selecteds)
    {
        var coreType = selecteds.FirstOrDefault()?.CoreType == ECoreType.sing_box ? ECoreType.sing_box : ECoreType.Xray;
        var fileName = string.Format(Global.CoreSpeedtestConfigFileName, Utils.GetGuid(false));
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
            if (_processPreService != null)
            {
                await _processPreService.StopAsync();
                _processPreService.Dispose();
                _processPreService = null;
            }

            if (_processService != null)
            {
                await _processService.StopAsync();
                _processService.Dispose();
                _processService = null;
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

    private static async Task<bool> WaitForProxyPort(CoreConfigContext mainContext, CoreConfigContext? preContext)
    {
        if (preContext is null || !preContext.IsTunEnabled)
        {
            return true;
        }

        using var rootCts = new CancellationTokenSource(Global.LocalFetch);
        var rootToken = rootCts.Token;

        var mainPort = preContext.Node.Port;
        var extraPorts = mainContext.CustomRuleServers.Keys
            .Where(p => p > 0 && p != mainPort)
            .Distinct()
            .ToList();

        var mainReady = await WaitForSocksPortAsync(mainPort, rootToken);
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

                var read = await stream.ReadAsync(buf.AsMemory(0, 2), linkedToken);

                // Server selection: VER=5 and an acceptable auth method (not 0xFF) - proxy is ready.
                if (read == 2 && buf[0] == 0x05 && buf[1] != 0xFF)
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
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
            {
                try
                {
                    await Task.Delay(50, rootToken);
                }
                catch (OperationCanceledException)
                {
                    Logging.SaveLog($"WaitForProxyPort Timeout waiting for proxy port {port} to be ready.");
                    return false;
                }
            }
            catch
            {
                // Ignore transient handshake errors and retry until rootToken expires
            }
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
