namespace ServiceLib.Manager;

/// <summary>Coalesce physical link changes, revalidate the final route and preserve manual decisions.</summary>
public sealed class NetworkResumeManager
{
    private static readonly Lazy<NetworkResumeManager> _instance = new(() => new()
    {
        Connected = () => CoreManager.Instance.ChecksConnected,
        Blocked = () => KillSwitchManager.Instance.IsEngaged,
        Held = () => SwitchPause.Instance.Current.ProfileHeld,
        Receiving = () => CoreManager.Instance.Progress is { Phase: ConnectionProgress.Stage.Checking } progress
            && progress.Profile == AppManager.Instance.Config.IndexId && !CoreManager.Instance.HasCoreDied
            && progress.Times.Receiving,
        Record = action => CoreManager.Instance.Checks.Record(action),
    });
    public static NetworkResumeManager Instance => _instance.Value;
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SleepGap = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan WaitForInternet = TimeSpan.FromSeconds(90);
    private const int MinBetweenReconnectsMs = 60_000;
    private const string InternetProbeUrl = "https://ya.ru/";

    internal Func<long> Now { get; init; } = () => Environment.TickCount64;
    internal Func<bool> Connected { get; init; } = () => true;
    internal Func<bool> Blocked { get; init; } = () => false;
    internal Func<bool> Held { get; init; } = () => false;
    internal Func<bool> Receiving { get; init; } = () => false;
    internal Action<CheckEvent>? Record { get; init; }

    private sealed record Pending(string Link, string? OriginCard, long Revision, int Generation);
    private volatile Pending? _pending;
    private volatile string? _fingerprint;
    private CancellationTokenSource? _cts;
    private long _nextReconnect;
    private int _addressChanged, _routeLost, _networkGeneration;
    private volatile bool _recovering;
    private volatile int _stage = -1;

    public bool IsRecovering => _recovering;
    internal int NetworkGeneration => Volatile.Read(ref _networkGeneration);
    private int _linkRevision;
    internal int LinkRevision => Volatile.Read(ref _linkRevision);
    internal bool HasPending => _pending != null;
    internal bool MissingLink => (CheckEvent)_stage is CheckEvent.NoInterface or CheckEvent.WaitingAddress;
    internal string Detail => _stage switch
    {
        < 0 => "",
        (int)CheckEvent.RouteWorking when !Receiving() => "",
        (int)CheckEvent.ProbeUnavailable when Receiving() => "",
        var stage => AppText.CheckAction((CheckEvent)stage)
    };
    public event Action<bool>? ReconnectRequested;
    public event Action? RecoveryStarted;
    internal event Action<CheckEvent?>? CheckNetworkChanged;
    public event Action? NetworkSettled;

    public void NotifyRouteLost() => Interlocked.Exchange(ref _routeLost, 1);

    internal void CancelPending()
    {
        Interlocked.Increment(ref _networkGeneration);
        _pending = null;
        _stage = -1;
    }

    private void Report(CheckEvent stage)
    {
        if (_stage == (int)stage) return;
        _stage = (int)stage;
        Record?.Invoke(stage);
    }

    private bool Enabled(Config config) => config.ResumeReconnect != false && config.IndexId.IsNotEmpty()
        && config.ServiceChecks != ServiceCheckMode.Manual && Connected() && !Blocked();

    // Capture on the worker, then check on the UI thread and again under the core gate.
    internal Func<bool> CaptureGuard(Config config, Func<string?>? fingerprint = null)
    {
        var generation = NetworkGeneration;
        var revision = config.RecoveryRevision;
        var link = _fingerprint;
        var session = SwitchPause.Instance.CaptureProfileGuard();
        fingerprint ??= Fingerprint;
        return () =>
        {
            if (generation != NetworkGeneration || revision != config.RecoveryRevision || !Enabled(config)
                || Held() || !session() || link == null || Volatile.Read(ref _routeLost) != 0) return false;
            if (link == fingerprint()) return true;
            Interlocked.Exchange(ref _addressChanged, 1);
            return false;
        };
    }

    public void Start()
    {
        if (_cts != null) return;
        _cts = new CancellationTokenSource();
        _fingerprint = Fingerprint();
        NetworkChange.NetworkAddressChanged += OnAddressChanged;
        var token = _cts.Token;
        _ = Task.Run(() => LoopAsync(token), token);
    }

    public void Stop()
    {
        NetworkChange.NetworkAddressChanged -= OnAddressChanged;
        _cts?.Cancel();
        _cts = null;
        CancelPending();
    }

    private void OnAddressChanged(object? sender, EventArgs e) => Interlocked.Exchange(ref _addressChanged, 1);

    private async Task LoopAsync(CancellationToken token)
    {
        var last = DateTime.UtcNow;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Tick, token);
                var now = DateTime.UtcNow;
                var slept = IsSleepGap(Tick, now - last);
                last = now;
                var lost = Interlocked.Exchange(ref _routeLost, 0) != 0;
                var changed = Interlocked.Exchange(ref _addressChanged, 0) != 0;
                var config = AppManager.Instance.Config;
                if (!slept && !changed && !lost && !RecheckDue(config)
                    && !(MissingLink && Fingerprint() != null)) continue;

                var waiting = Stopwatch.StartNew();
                await HandleChangeAsync(config, slept, lost, SettleAsync, Fingerprint,
                    ct => WaitForInternetAsync(config, waiting, ct), token);
                last = DateTime.UtcNow;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex) { Logging.SaveLog($"NetworkResume: {ex.GetType().Name}"); }
        }
    }

    internal bool RecheckDue(Config config)
    {
        if (_pending is not { } pending) return false;
        if (pending.Revision != config.RecoveryRevision || pending.Generation != NetworkGeneration || !Enabled(config))
        {
            _pending = null;
            _stage = -1;
            return false;
        }
        if (Held()) return false;
        return Now() >= _nextReconnect;
    }

    private Task SettleAsync(CancellationToken token)
        => SettleAsync(Fingerprint, Task.Delay, token);

    internal async Task SettleAsync(Func<string?> fingerprint, Func<TimeSpan, CancellationToken, Task> delay, CancellationToken token)
    {
        // Identical fingerprints end a notification burst early. Never wait indefinitely for DHCP.
        var last = fingerprint();
        for (var i = 0; i < 4; i++)
        {
            Interlocked.Exchange(ref _addressChanged, 0);
            await delay(TimeSpan.FromSeconds(2), token);
            var current = fingerprint();
            if (current != null && current == last) return;
            last = current;
        }
    }

    /// <summary>The main loop serializes these cycles. A pending recheck never owns a timer of its own.</summary>
    public async Task HandleChangeAsync(Config config, bool slept, bool routeLost,
        Func<CancellationToken, Task> settle, Func<string?> fingerprint,
        Func<CancellationToken, Task<bool>> waitForInternet, CancellationToken token = default)
    {
        var revision = config.RecoveryRevision;
        var generation = NetworkGeneration;
        var old = _fingerprint;
        var origin = _pending is { } queued && queued.Revision == revision && queued.Generation == generation
            ? queued.OriginCard : CardOf(old);
        var reason = slept ? CheckEvent.Sleep : routeLost ? CheckEvent.RouteLost : CheckEvent.NetworkChanged;
        bool Current() => revision == config.RecoveryRevision && generation == NetworkGeneration && Enabled(config);
        void Begin()
        {
            if (_recovering) return;
            _recovering = true;
            _pending = null;
            _stage = -1;
            generation = Interlocked.Increment(ref _networkGeneration);
            Interlocked.Increment(ref _linkRevision);
            CheckNetworkChanged?.Invoke(reason);
            RecoveryStarted?.Invoke();
        }

        try
        {
            if (slept || routeLost && _pending == null) Begin();
            await settle(token);
            token.ThrowIfCancellationRequested();
            if (generation != NetworkGeneration) return;
            var observed = fingerprint();
            var pending = _pending;
            var due = RecheckDue(config) && pending?.Link == observed;
            if (!slept && old == observed && !due && (!routeLost || _pending != null))
            {
                if (observed == null) Report(_missing);
                return;
            }

            // Only observations made since the last network transition count as evidence.
            if (due && !slept && !routeLost && Receiving())
            {
                _pending = null;
                Report(CheckEvent.RouteWorking);
                return;
            }

            Begin();
            if (observed == null)
            {
                _fingerprint = null;
                Report(_missing);
            }
            if (!Current())
            {
                _fingerprint = observed;
                if (observed != null && old != observed) NetworkSettled?.Invoke();
                return;
            }

            if (observed != null && (Held() || Now() < _nextReconnect))
            {
                _fingerprint = observed;
                _pending = new(observed, origin, revision, generation);
                Report(Held() ? CheckEvent.RecoveryHeld : CheckEvent.RecheckPending);
                if (old != observed) NetworkSettled?.Invoke();
                return;
            }
            if (Held()) return;

            var session = SwitchPause.Instance.CaptureProfileGuard();
            var online = await waitForInternet(token);
            token.ThrowIfCancellationRequested();
            if (generation != NetworkGeneration) return;
            var current = fingerprint();
            if (current != observed)
            {
                _fingerprint = null;
                if (current == null)
                {
                    Report(_missing);
                    return;
                }
                if (!Current()) return;
                if (Held() || !session())
                {
                    _fingerprint = current;
                    _pending = new(current, origin, revision, generation);
                    Report(CheckEvent.RecoveryHeld);
                    return;
                }
                // The old answer proves nothing about the next link. Use the same time budget.
                online = await waitForInternet(token);
                token.ThrowIfCancellationRequested();
                if (generation != NetworkGeneration) return;
                if (current != fingerprint())
                {
                    Interlocked.Exchange(ref _addressChanged, 1);
                    return;
                }
            }
            _fingerprint = current;
            if (current == null) { Report(_missing); return; }
            if (!Current()) return;
            if (Held() || !session())
            {
                _pending = new(current, origin, revision, generation);
                Report(CheckEvent.RecoveryHeld);
                return;
            }
            if (Volatile.Read(ref _routeLost) != 0) return;
            if (!online)
            {
                Report(CheckEvent.ProbeUnavailable);
                return;
            }
            _nextReconnect = Now() + MinBetweenReconnectsMs;
            _stage = -1;
            Record?.Invoke(CheckEvent.RecoveryRequested);
            Logging.SaveLog($"NetworkResume: {reason}, reload requested");
            ReconnectRequested?.Invoke(origin != CardOf(current));
        }
        finally
        {
            if (_recovering)
            {
                _recovering = false;
                CheckNetworkChanged?.Invoke(null);
            }
        }
    }

    internal static bool MayProbe(Config config)
    {
        if (config.KillSwitchEnabled || config.ResumeReconnect == false || config.ServiceChecks == ServiceCheckMode.Manual
            || config.EmergencyItem?.Active == true || config.ConnectionRulesOverride != null || config.AutoFixSites == false)
            return false;
        lock (ConnectionRulesManager.RulesLock)
        {
            foreach (var rule in config.ConnectionRules ?? [])
            {
                if (!rule.Enabled || rule.Mode is EConnectionMode.Direct or EConnectionMode.Zapret) continue;
                var (domains, ips, apps) = ConnectionRuleCompiler.Expand(rule, []);
                if (ips.Count > 0 || domains.Any(d => SiteAutoFixPolicy.MatchesDomain(d, "ya.ru") != false)
                    || apps.Any(a => a.Contains("Detour", StringComparison.OrdinalIgnoreCase))) return false;
            }
        }
        return true;
    }

    private async Task<bool> WaitForInternetAsync(Config config, Stopwatch waiting, CancellationToken token)
    {
        var revision = config.RecoveryRevision;
        while (waiting.Elapsed < WaitForInternet && revision == config.RecoveryRevision && Enabled(config) && !Held())
        {
            token.ThrowIfCancellationRequested();
            var link = Fingerprint();
            if (link == null) Report(_missing);
            else
            {
                // A restricted network uses the stable local link. It never grants a direct test exception.
                if (!MayProbe(config)) return true;
                if (await ZapretWatchdog.ProbeInternetAsync(InternetProbeUrl, token)) return true;
                Report(CheckEvent.ProbeUnavailable);
                if (link != Fingerprint()) return false;
            }
            await Task.Delay(Tick, token);
        }
        return false;
    }

    public static bool IsSleepGap(TimeSpan expected, TimeSpan actual) => actual - expected > SleepGap;

    public static bool ShouldReconnect(bool slept, string? oldFingerprint, string? newFingerprint)
        => slept || (newFingerprint != null && oldFingerprint != newFingerprint);

    private static string? CardOf(string? fingerprint) => fingerprint?.Split('|')[0];
    private CheckEvent _missing = CheckEvent.NoInterface;

    private string? Fingerprint() => PhysicalLink(out _missing);

    internal static string? PhysicalLink(out CheckEvent missing)
    {
        missing = CheckEvent.NoInterface;
        try
        {
            if (NetworkUtils.GetDefaultPhysicalInterface() is not { OperationalStatus: OperationalStatus.Up } card)
                return null;
            var properties = card.GetIPProperties();
            missing = CheckEvent.WaitingAddress;
            return Link(card.Id, properties.GatewayAddresses.Select(g => g.Address),
                properties.UnicastAddresses.Select(a => a.Address));
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"NetworkResume: {ex.GetType().Name}");
            return null;
        }
    }

    internal static string? Link(string card, IEnumerable<IPAddress> gateways, IEnumerable<IPAddress> addresses)
    {
        static bool Usable(IPAddress ip)
        {
            if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.None)
                || ip.Equals(IPAddress.IPv6Any) || ip.IsIPv6LinkLocal || ip.IsIPv6Multicast) return false;
            var bytes = ip.GetAddressBytes();
            return ip.AddressFamily != AddressFamily.InterNetwork || !(bytes[0] == 169 && bytes[1] == 254);
        }

        static string Sorted(IEnumerable<IPAddress> ips) =>
            string.Join(',', ips.Select(i => i.ToString()).Distinct().Order(StringComparer.Ordinal));
        var usable = Sorted(addresses.Where(Usable));
        return usable.Length == 0 ? null : $"{card}|{Sorted(gateways)}|{usable}";
    }
}
