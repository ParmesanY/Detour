using System.Net.NetworkInformation;

namespace ServiceLib.Manager;

/// <summary>
/// Makes "zapret then VPN" rules safe: such a rule goes through the VPN until zapret has been
/// shown to work for every key host of the service over the direct path, and goes back to the
/// VPN as soon as zapret stops working. Checks bypass the tunnel (they are bound to the physical
/// network card), so they test the real direct path whatever the rule currently routes through.
/// </summary>
public class ZapretWatchdog
{
    private static readonly Lazy<ZapretWatchdog> _instance = new(() => new(ProbeAsync, () => DateTime.Now, ServiceJournal.Instance));
    public static ZapretWatchdog Instance => _instance.Value;

    private const string _tag = "ZapretWatchdog";
    internal const string SelectorPrefix = "detour-zapret-";

    /// <summary>Failed checks in a row before a rule leaves zapret for the VPN.</summary>
    public const int FailuresToFallback = 2;

    /// <summary>Successful checks in a row before a rule moves from the VPN to zapret.</summary>
    public const int SuccessesToUseZapret = 2;

    public static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(30);

    /// <summary>Base stay on VPN after a runtime fallback before retrying zapret (grows with repeated fallbacks).</summary>
    public static readonly TimeSpan BaseVpnStayAfterFallback = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan MaxVpnStayAfterFallback = TimeSpan.FromMinutes(15);

    /// <summary>Exponential cooldown on VPN after zapret failed at runtime: 3m, 6m, 12m, 15m cap.</summary>
    public static TimeSpan VpnStayDuration(int fallbackCount)
    {
        var factor = fallbackCount <= 1 ? 1 : fallbackCount == 2 ? 2 : fallbackCount == 3 ? 4 : 5;
        var stay = TimeSpan.FromTicks(BaseVpnStayAfterFallback.Ticks * factor);
        return stay > MaxVpnStayAfterFallback ? MaxVpnStayAfterFallback : stay;
    }

    // A connection frozen by DPI typically stalls after ~16 KB, so a check must get past that.
    private const int ProbeBytes = 24 * 1024;
    private static readonly TimeSpan _probeTimeout = TimeSpan.FromSeconds(12);

    private readonly Func<string, CancellationToken, Task<bool>> _probe;
    private readonly Func<string, string, CancellationToken, Task<bool>> _select;
    // Null while disconnected, empty for cores that still need a reload.
    internal volatile IReadOnlyDictionary<string, (string Tag, string Vpn)>? Selectors;
    private readonly Func<DateTime> _now;
    private readonly ServiceJournal? _journal;
    private readonly Dictionary<string, int> _failures = [];
    private readonly Dictionary<string, int> _successes = [];
    internal SwitchPause Pause { get; init; } = SwitchPause.Instance;
    private long _pauseRevision;
    private int _started;
    private DateTime _startedAt;

    public ZapretWatchdog(Func<string, CancellationToken, Task<bool>> probe, Func<DateTime> now, ServiceJournal? journal = null,
        Func<string, string, CancellationToken, Task<bool>>? select = null)
    {
        _probe = probe;
        _select = select ?? ClashApiManager.Instance.SetActiveProxy;
        _now = now;
        _journal = journal;
    }

    /// <summary>
    /// On start every "zapret then VPN" rule goes through the VPN: nothing is known yet about
    /// zapret on this network, and the user should not lose the site while it is being checked.
    /// </summary>
    public static void ResetToVpn(IEnumerable<ConnectionRule>? rules)
    {
        lock (ConnectionRulesManager.RulesLock)
        {
            foreach (var rule in (rules ?? []).Where(r => r.Mode == EConnectionMode.ZapretThenVpn))
            {
                rule.FallbackActive = true;
                rule.FallbackSince = null;
            }
        }
    }

    // The strategy picker runs winws temporarily even when zapret is disabled in routing.
    internal static bool CanWatch(Config config, bool selecting)
        => config.ZapretItem?.Enabled == true && !selecting && config.ConnectionRulesOverride == null;

    public void Start(Config config)
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
        {
            return;
        }
        _startedAt = _now();
        var zapret = ZapretManager.Instance;
        bool Ready() => zapret.IsRunning && CanWatch(config, zapret.IsSelecting);
        Task.Run(async () =>
        {
            // First check soon after start, then every CheckInterval.
            await Task.Delay(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            while (true)
            {
                try
                {
                    if (Selectors is { } session && Ready())
                    {
                        List<ConnectionRule> rulesSnapshot;
                        lock (ConnectionRulesManager.RulesLock)
                        {
                            rulesSnapshot = config.ConnectionRules?.ToList() ?? [];
                        }
                        var messages = await CheckOnceAsync(rulesSnapshot, activeConfig: config);
                        if (messages.Count > 0 && session == Selectors && Ready())
                        {
                            await ConfigHandler.SaveConfig(config);
                            foreach (var (message, live) in messages)
                            {
                                NoticeManager.Instance.Enqueue(message);
                                Logging.SaveLog($"{_tag} ({(live ? "selector" : "reload")}): {message}");
                            }
                            if (messages.Any(m => !m.Live) && session == Selectors && Ready() && !Pause.Current.ProfileHeld)
                            {
                                AppEvents.CoreReloadRequested.Publish();
                            }
                        }

                        // Rules stuck on the VPN: the strategy stopped working, look for a new one.
                        lock (ConnectionRulesManager.RulesLock)
                        {
                            rulesSnapshot = config.ConnectionRules?.ToList() ?? [];
                        }
                        if (session == Selectors && Ready() && !Pause.Current.ProfileHeld && config.ZapretItem.AutoHeal
                            && ZapretHealer.ShouldHeal(rulesSnapshot, _now(), _startedAt, ZapretHealer.LastHeal))
                        {
                            var healed = await ZapretHealer.HealAsync(config);
                            if (healed != null)
                            {
                                NoticeManager.Instance.Enqueue(healed);
                                Logging.SaveLog($"{_tag}: {healed}");
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logging.SaveLog(_tag, ex);
                }
                await Task.Delay(CheckInterval).ConfigureAwait(false);
            }
        });
    }

    /// <summary>
    /// One check round. Only changes not applied live need a core reload.
    /// </summary>
    public async Task<List<(string Message, bool Live)>> CheckOnceAsync(IList<ConnectionRule> rules, CancellationToken cancellationToken = default,
        Config? activeConfig = null)
    {
        var messages = new List<(string, bool)>();
        var session = Selectors;
        var profile = activeConfig?.IndexId;
        var pause = Pause.Current;
        if (_pauseRevision != pause.Revision)
        {
            _pauseRevision = pause.Revision;
            _successes.Clear();
            _failures.Clear();
        }
        bool CurrentSession() => session == Selectors && activeConfig?.IndexId == profile && Pause.Current == pause
            && (activeConfig == null || CanWatch(activeConfig, ZapretManager.Instance.IsSelecting));
        List<ConnectionRule> snapshot;
        lock (ConnectionRulesManager.RulesLock)
        {
            snapshot = rules.Where(r => r.Enabled && r.Mode == EConnectionMode.ZapretThenVpn).ToList();
        }
        var now = _now();
        foreach (var rule in snapshot)
        {
            if (!CurrentSession()) break;
            if (pause.HoldsSelector(session?.GetValueOrDefault(rule.Id).Tag)) continue;
            var urls = ProbeUrls(rule);
            if (urls.Count == 0)
            {
                continue;
            }

            // After a runtime fallback to VPN, wait out the per-rule cooldown before probing/switching back
            // to stop 1-minute zapret <-> VPN reload storms. Initial startup (FallbackSince == null) probes at once.
            if (rule.FallbackActive && rule.FallbackSince is { } since && now - since < VpnStayDuration(rule.FallbackCount))
            {
                continue;
            }

            // Every key host must work: a service is broken if e.g. its gateway or video host is blocked.
            var onVpn = rule.FallbackActive;
            var target = rule.Target;
            var server = rule.Server;
            bool Current() => CurrentSession() && rule.Enabled && rule.Mode == EConnectionMode.ZapretThenVpn
                && rule.FallbackActive == onVpn && rule.Target == target && rule.Server == server
                && (activeConfig == null || activeConfig.ConnectionRules?.Contains(rule) == true);

            var results = await Task.WhenAll(urls.Select(u => _probe(u, cancellationToken)));
            lock (ConnectionRulesManager.RulesLock)
            {
                if (!Current() || !ShouldSwitch(rule, results.All(ok => ok))) continue;
            }

            var live = false;
            if (session != null && session.TryGetValue(rule.Id, out var selector))
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                try
                {
                    if (!await Pause.ConfirmAsync(timeout.Token) || !Current()) continue;
                    live = await _select(selector.Tag, onVpn ? Global.DirectTag : selector.Vpn, timeout.Token);
                    if (live && session == Selectors && Pause.Current != pause)
                    {
                        await _select(selector.Tag, onVpn ? selector.Vpn : Global.DirectTag, cancellationToken);
                        continue;
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
                if (!live)
                {
                    Logging.SaveLog($"{_tag}: selector update failed, keeping current route and retrying next round");
                    continue;
                }
            }
            lock (ConnectionRulesManager.RulesLock)
            {
                if (!Current()) continue;
                rule.FallbackActive = !onVpn;
                rule.FallbackSince = onVpn ? null : _now();
                if (!onVpn) rule.FallbackCount++;
                _successes[rule.Id] = 0;
                _failures[rule.Id] = 0;
                _journal?.Switched(rule, _now());
                messages.Add((string.Format(onVpn ? AppText.WatchdogToZapret : AppText.WatchdogToVpn, DisplayName(rule)), live));
            }
        }
        return messages;
    }

    private bool ShouldSwitch(ConnectionRule rule, bool works)
    {
        var counts = rule.FallbackActive ? _successes : _failures;
        var switchNeeded = rule.FallbackActive ? works : !works;
        counts[rule.Id] = switchNeeded ? counts.GetValueOrDefault(rule.Id) + 1 : 0;
        return counts[rule.Id] >= (rule.FallbackActive ? SuccessesToUseZapret : FailuresToFallback);
    }

    /// <summary>
    /// URLs that must all work for a rule: the preset's own check list (site, gateway, CDN)
    /// or the first plain domain of the target.
    /// </summary>
    public static List<string> ProbeUrls(ConnectionRule rule)
    {
        var preset = ConnectionRuleParser.GetTargetKind(rule.Target.Trim()) == EConnectionTarget.Preset
            ? ConnectionPresets.Find(rule.Target.Trim())
            : null;
        if (preset?.ProbeUrls is { Count: > 0 } list)
        {
            return [.. list];
        }
        return ProbeUrl(rule) is { } single ? [single] : [];
    }

    /// <summary>Main URL of a rule: the first plain domain of the target or its preset.</summary>
    public static string? ProbeUrl(ConnectionRule rule)
    {
        var target = rule.Target.Trim();
        var domain = ConnectionRuleParser.GetTargetKind(target) switch
        {
            EConnectionTarget.Preset => ConnectionPresets.Find(target)?.Domains.FirstOrDefault(d => !d.Contains(':')),
            EConnectionTarget.Domain when !target.Contains(':') => target,
            _ => null,
        };
        return domain is null ? null : $"https://{domain}/";
    }

    private static string DisplayName(ConnectionRule rule)
    {
        return ConnectionPresets.Find(rule.Target)?.Name ?? rule.Target;
    }

    /// <summary>
    /// Fetches the URL over the direct path (direct + zapret), bypassing the VPN tunnel: the socket
    /// is bound to the physical network card's address, so TUN routes don't catch it. Success: the
    /// response ended, or enough bytes came through to rule out a DPI freeze. Any HTTP status
    /// counts, it only matters that data flows.
    /// </summary>
    public static Task<bool> ProbeAsync(string url, CancellationToken cancellationToken)
        => ProbeAsync(url, ZapretManager.UsesTpws, cancellationToken);

    /// <summary>The same path without the "TLS records" cut: internet checks and the no-bypass baseline.</summary>
    public static Task<bool> ProbeInternetAsync(string url, CancellationToken cancellationToken)
        => ProbeAsync(url, ZapretManager.UsesTpws, cancellationToken, splitRecords: false);

    /// <param name="viaTpws">macOS/Linux: through the tpws SOCKS proxy (the zapret path) or plain direct.</param>
    public static async Task<bool> ProbeAsync(string url, bool viaTpws, CancellationToken cancellationToken, bool splitRecords = true)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(_probeTimeout);
        try
        {
            var localAddress = PhysicalIPv4Address();
            // macOS/Linux: zapret is the tpws SOCKS proxy, so the check goes through it (tpws itself
            // connects directly: under TUN the cores route its process past the tunnel).
            var tpwsPort = viaTpws && ZapretManager.UsesTpws ? AppManager.Instance.Config.ZapretItem.SocksPort : 0;
            // Windows "TLS records" mode: the sites go through the core, which cuts the handshake; the probe does the same.
            var records = splitRecords ? ZapretManager.SiteRecords(AppManager.Instance.Config?.ZapretItem) : null;
            using var handler = tpwsPort > 0
                ? new SocketsHttpHandler
                {
                    UseProxy = true,
                    Proxy = new WebProxy($"socks5://127.0.0.1:{tpwsPort}"),
                    AllowAutoRedirect = true,
                }
                : new SocketsHttpHandler
                {
                    UseProxy = false,
                    AllowAutoRedirect = true,
                    ConnectCallback = async (ctx, ct) =>
                    {
                        var addresses = await ResolveDirectAsync(ctx.DnsEndPoint.Host, localAddress, ct);
                        var stream = await ConnectBoundAsync(addresses, ctx.DnsEndPoint.Port, localAddress, ct);
                        return records is null
                            ? stream
                            : new TlsRecordSplitStream(stream, records.Lengths, int.TryParse(records.MaxSplit, out var ms) ? ms : 0);
                    },
                };
            using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/142.0 Safari/537.36");

            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
            var buffer = new byte[8192];
            var total = 0;
            while (total < ProbeBytes)
            {
                var read = await stream.ReadAsync(buffer, cts.Token);
                if (read == 0)
                {
                    return true;
                }
                total += read;
            }
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    internal static async Task<Stream> ConnectBoundAsync(IPAddress[] addresses, int port, IPAddress? localAddress, CancellationToken ct)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            if (localAddress != null && !addresses.All(IPAddress.IsLoopback))
            {
                NetworkUtils.BindSocketToPhysicalInterface(socket, localAddress);
            }
            await socket.ConnectAsync(addresses, port, ct);
            return new NetworkStream(socket, true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    /// IPv4 addresses of <paramref name="host" /> for a direct connection. The system resolver is no
    /// good here: under TUN it returns fake IPs that only work inside the tunnel, and without TUN it
    /// is the ISP's DNS, which returns stub addresses for blocked domains. So DoH over the physical
    /// card first, the system resolver (minus fake IPs) as a last resort.
    /// </summary>
    internal static async Task<IPAddress[]> ResolveDirectAsync(string host, IPAddress? localAddress, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var literal))
        {
            return [literal];
        }
        // DoH to several providers, then DNS over TCP (DirectDns): DoH to Google/Cloudflare alone broke on
        // several ISPs in 08.2026.
        var ips = await DirectDns.ResolveAsync(host, localAddress, ct);
        if (ips.Length > 0)
        {
            return ips;
        }
        var system = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, ct);
        return system.Where(a => !IsFakeIp(a)).ToArray();
    }

    /// <summary>A records from a DNS JSON API answer (Google/Cloudflare format).</summary>
    public static IPAddress[] ParseDohAnswer(string json)
    {
        try
        {
            var answer = JsonNode.Parse(json)?["Answer"]?.AsArray();
            return answer is null
                ? []
                : answer.Where(a => a?["type"]?.GetValue<int>() == 1)
                    .Select(a => IPAddress.TryParse(a!["data"]?.GetValue<string>(), out var ip) ? ip : null)
                    .Where(ip => ip != null && !IsFakeIp(ip))
                    .Select(ip => ip!)
                    .ToArray();
        }
        catch
        {
            return [];
        }
    }

    /// <summary>sing-box/Xray fake-IP range 198.18.0.0/15.</summary>
    internal static bool IsFakeIp(IPAddress a)
    {
        return a.AddressFamily == AddressFamily.InterNetwork && a.GetAddressBytes() is [198, 18 or 19, ..];
    }

    /// <summary>IPv4 address of the default physical network card (not the TUN adapter).</summary>
    internal static IPAddress? PhysicalIPv4Address() => NetworkUtils.GetDefaultPhysicalIPv4Address();
}
