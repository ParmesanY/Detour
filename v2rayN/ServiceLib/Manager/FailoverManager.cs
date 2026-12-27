using System.Net;

namespace ServiceLib.Manager;

/// <summary>
/// Auto failover: while a VPN server is active, a request goes through the local proxy every 30 s.
/// After 3 failures in a row, unless a second endpoint still transfers data, and only if
/// the internet itself works (a Russian site over the physical
/// card, bypassing TUN), the next server of the same group is picked: lowest last ping first, then
/// list order. Servers tried in the last 10 minutes are skipped, and at most 5 switches happen in that
/// window, so a dead network or a dead subscription doesn't cycle the list forever.
/// </summary>
public sealed class FailoverManager
{
    private static readonly Lazy<FailoverManager> _instance = new(() => new());
    public static FailoverManager Instance => _instance.Value;
    private const string _tag = "Failover";

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
    private const int FailuresToSwitch = 3;
    private const int MaxSwitchesPerWindow = 5;
    private const string ProbeUrl = "https://www.gstatic.com/generate_204";
    private const string InternetProbeUrl = "https://ya.ru/";

    private readonly Dictionary<string, DateTime> _tried = new();
    private readonly List<DateTime> _switches = [];
    private CancellationTokenSource? _cts;
    private int _failures;
    private bool _heldNotified;
    private bool _whitelistNotified;
    private bool _frozenNotified;
    private bool _frozenEpisode;
    private DateTime _udpFailedAt = DateTime.MinValue;
    private int _ticks;

    /// <summary>A 64 KB download every 10 ticks (5 min): the TSPU freeze stops TCP after ~15-20 KB.</summary>
    private const int BulkEvery = 10;
    private const int BulkBytes = 64 * 1024;
    private const string BulkProbeUrl = "https://speed.cloudflare.com/__down?bytes=65536";
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(10);
    private DateTime _quietUntil = DateTime.MinValue;
    private long _generation;

    public readonly record struct ProbeContext(string ServerId, long Generation)
    {
        internal SwitchPause.State Pause { get; init; }
    }

    private readonly SwitchPause _pause;
    public FailoverManager() : this(SwitchPause.Instance) { }
    internal FailoverManager(SwitchPause pause) => _pause = pause;
    private long _pauseRevision;

    public ProbeContext Capture(Config config) => new(config.IndexId, Interlocked.Read(ref _generation)) { Pause = _pause.Current };

    private bool ProbeStillValid(Config config, ProbeContext context) => context == Capture(config)
        && config.AutoFailover && config.EmergencyItem?.Active != true;

    public bool IsCurrent(Config config, ProbeContext context) => !context.Pause.ProfileHeld && ProbeStillValid(config, context);

    /// <summary>Raised (any thread) with the server to switch to; the UI applies it like a manual pick.</summary>
    public event Action<string, string, ProbeContext>? SwitchRequested;

    public void Start()
    {
        if (_cts != null)
        {
            return;
        }
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _ = Task.Run(() => LoopAsync(token), token);
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts = null;
    }

    /// <summary>Discard probes from the old network or core, even if the server ID stayed the same.</summary>
    public void NotifyReloaded()
    {
        _failures = 0;
        _frozenEpisode = false;
        _quietUntil = DateTime.Now + Grace;
        Interlocked.Increment(ref _generation);
    }

    private async Task LoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Interval, token);
                await TickAsync(token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Logging.SaveLog(_tag, ex);
            }
        }
    }

    private async Task TickAsync(CancellationToken token)
    {
        var config = AppManager.Instance.Config;
        var context = Capture(config);
        if (context.Pause.Revision != _pauseRevision)
        {
            _pauseRevision = context.Pause.Revision;
            _failures = 0;
            _heldNotified = false;
            _frozenEpisode = false;
        }
        if (NetworkResumeManager.Instance.IsRecovering || !config.AutoFailover
            || config.IndexId.IsNullOrEmpty() || DateTime.Now < _quietUntil
            || config.EmergencyItem?.Active == true)
        {
            return;
        }

        var progress = CoreManager.Instance.Progress;
        var timing = progress?.Times;
        var alive = await ProbeProxyAsync(token);
        var evidence = alive ? ConnectionProgress.Evidence.Reply : ConnectionProgress.Evidence.NoReply;
        if (!ProbeStillValid(config, context)) return;
        // A server the ISP freezes still answers small requests: every few ticks pull 64 KB too.
        if (alive && (++_ticks % BulkEvery == 0 || _failures > 0))
        {
            var (outcome, received) = await ProbeBulkAsync(token);
            if (!ProbeStillValid(config, context)) return;
            if (outcome is { } verdict)
            {
                var kind = await CurrentKindAsync(config);
                if (!ProbeStillValid(config, context)) return;
                TransportStats.Instance.Record(kind, verdict);
            }
            if (outcome == TransportStats.Outcome.Frozen)
            {
                evidence = ConnectionProgress.Evidence.Stalled;
                alive = false;
                _frozenEpisode = true;
                Logging.SaveLog($"{_tag}: data stops after {received / 1024} KB through the VPN: frozen");
                if (!_frozenNotified)
                {
                    _frozenNotified = true;
                    NoticeManager.Instance.Enqueue(string.Format(AppText.FailoverFrozen, received / 1024));
                }
            }
            else if (outcome == TransportStats.Outcome.Ok) evidence = ConnectionProgress.Evidence.Data;
        }
        else if (!alive)
        {
            // Both attempts use gstatic. A failure there can be specific to that site or exit.
            alive = await ConfirmTransferAsync(config, context, _failures + 1, ProbeBulkAsync, token);
            if (!ProbeStillValid(config, context)) return;
            if (alive)
            {
                evidence = ConnectionProgress.Evidence.Data;
                Logging.SaveLog($"{_tag}: primary check failed but a second endpoint transferred 64 KiB, keeping server");
            }
        }
        if (progress is { Phase: ConnectionProgress.Stage.Checking, Groups.Count: 0 }
            && progress.Profile == context.ServerId
            && timing != null && !(evidence == ConnectionProgress.Evidence.Reply && timing.Result == ConnectionProgress.Evidence.Data))
            timing.Result = evidence;
        if (alive)
        {
            _failures = 0;
            _heldNotified = false;
            _frozenNotified = false;
            _frozenEpisode = false;
            return;
        }
        _failures++;
        Logging.SaveLog($"{_tag}: probe through the VPN failed ({_failures}/{FailuresToSwitch})");
        if (_failures < FailuresToSwitch)
        {
            return;
        }

        if (context.Pause.ProfileHeld)
        {
            if (!_heldNotified)
            {
                NoticeManager.Instance.Enqueue(context.Pause.Game
                    ? string.Format(AppText.GameModeHeldServer, GameModeManager.Instance.ActiveGame)
                    : AppText.SwitchPausedOffline);
                _heldNotified = true;
            }
            _failures = 0;
            return;
        }
        var online = await ZapretWatchdog.ProbeInternetAsync(InternetProbeUrl, token);
        if (!IsCurrent(config, context)) return;
        if (!online)
        {
            Logging.SaveLog($"{_tag}: the direct path is down too, no internet: not switching");
            _failures = 0;
            return;
        }

        var now = DateTime.Now;
        var currentKind = await CurrentKindAsync(config);
        if (!IsCurrent(config, context)) return;
        var currentIsUdp = TransportStats.IsUdp(currentKind);
        if (_failures == FailuresToSwitch)
        {
            // The internet works and the VPN doesn't: one failed check of this transport (once per episode).
            TransportStats.Instance.Record(currentKind, TransportStats.Outcome.Fail);
            if (currentIsUdp)
            {
                _udpFailedAt = now;
            }
        }

        // Russian sites open directly, foreign ones don't even directly: a white list (mobile networks, by IP).
        // Going through the server list then only burns time; only a relay on a Russian IP can get through.
        var whitelist = await LooksLikeWhitelistAsync(token);
        if (!IsCurrent(config, context)) return;
        if (whitelist)
        {
            Logging.SaveLog($"{_tag}: Russian sites open directly, foreign ones don't: looks like a white list");
        }
        else
        {
            _whitelistNotified = false;
        }

        _switches.RemoveAll(t => now - t > Window);
        foreach (var key in _tried.Where(kv => now - kv.Value > Window).Select(kv => kv.Key).ToList())
        {
            _tried.Remove(key);
        }
        if (_switches.Count >= MaxSwitchesPerWindow)
        {
            Logging.SaveLog($"{_tag}: {MaxSwitchesPerWindow} switches in {Window.TotalMinutes} min, pausing");
            _quietUntil = now + Window;
            return;
        }

        var current = await AppManager.Instance.GetProfileItem(context.ServerId);
        var group = await AppManager.Instance.ProfileItems(current?.Subid ?? config.SubIndexId) ?? [];
        var exs = (await ProfileExManager.Instance.GetProfileExs()).ToDictionary(e => e.IndexId, e => e);
        // Servers on hosting networks Russian ISPs freeze as a whole go last (within the same country).
        HashSet<string> frozen;
        try
        {
            using var lookup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            // The current server first: its AS is needed to prefer another network.
            frozen = await ServerNetworkCheck.FrozenServersAsync(group.OrderBy(p => p.IndexId == config.IndexId ? 0 : 1), lookup.Token);
            frozen.Remove(config.IndexId);
        }
        catch (OperationCanceledException)
        {
            frozen = [];
        }
        var currentHost = ServerHost(current);
        var currentAsn = ServerNetworkCheck.CachedAsn(current?.Address);
        await TransportStats.Instance.RefreshHintsAsync(config, token);
        if (!IsCurrent(config, context)) return;
        var candidates = group.Select(p =>
            {
                var kind = TransportStats.KindOf(p);
                return new Candidate(p.IndexId,
                    exs.TryGetValue(p.IndexId, out var ex) ? ex.Delay : 0,
                    exs.TryGetValue(p.IndexId, out var ex2) ? ex2.Sort : 0,
                    ServerNameFormatter.ExitCountry(p.Remarks),
                    frozen.Contains(p.IndexId),
                    ServerNameFormatter.IsRussianRelay(p.Remarks),
                    currentHost != null && string.Equals(ServerHost(p), currentHost, StringComparison.OrdinalIgnoreCase),
                    currentAsn > 0 && ServerNetworkCheck.CachedAsn(p.Address) == currentAsn,
                    TransportStats.Instance.ScoreOrPrior(kind),
                    TransportStats.IsUdp(kind));
            })
            .ToList();
        var preferUdp = ShouldPreferUdp(_frozenEpisode, currentIsUdp, now, _udpFailedAt);
        if (preferUdp && !whitelist)
        {
            Logging.SaveLog($"{_tag}: TCP froze, preferring a UDP backup transport if available");
        }
        var next = whitelist
            ? PickNextUnderWhitelist(candidates, config.IndexId, _tried.Keys)
            : PickNext(candidates, config.IndexId, _tried.Keys, ServerNameFormatter.ExitCountry(current?.Remarks), preferUdp);
        if (!IsCurrent(config, context)) return;
        if (next == null && whitelist)
        {
            Logging.SaveLog($"{_tag}: white list and no Russian relay to try: pausing");
            if (!_whitelistNotified)
            {
                _whitelistNotified = true;
                NoticeManager.Instance.Enqueue(AppText.FailoverWhitelist);
            }
            _quietUntil = now + Window;
            return;
        }
        if (next == null)
        {
            Logging.SaveLog($"{_tag}: no other server to try");
            EmergencyModeManager.Instance.Offer();
            _quietUntil = now + Window;
            return;
        }

        _tried[context.ServerId] = now;
        _switches.Add(now);
        _failures = 0;
        _frozenEpisode = false;
        _quietUntil = now + Grace;
        var nextItem = group.First(p => p.IndexId == next);
        Logging.SaveLog($"{_tag}: switching to {nextItem.Remarks}");
        SwitchRequested?.Invoke(next, nextItem.Remarks, context);
    }

    internal async Task<bool> ConfirmTransferAsync(Config config, ProbeContext context, int failures,
        Func<CancellationToken, Task<(TransportStats.Outcome? Outcome, long Received)>> probe, CancellationToken token)
    {
        if (failures < FailuresToSwitch || !ProbeStillValid(config, context)) return false;
        lock (ConnectionRulesManager.RulesLock)
        {
            // An explicit direct route or a different server cannot confirm the main path.
            var rule = SiteCheckManager.FindRule(config.ConnectionRules, new Uri(BulkProbeUrl).Host);
            if (config.ConnectionRulesOverride is not (null or EConnectionMode.Vpn)
                || rule != null && (rule.Mode == EConnectionMode.Block || !string.IsNullOrEmpty(rule.Server)
                    || (config.ConnectionRulesOverride ?? ConnectionRuleCompiler.EffectiveMode(rule)) != EConnectionMode.Vpn))
                return false;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var (outcome, received) = await probe(limit.Token);
            return ProbeStillValid(config, context) && !limit.IsCancellationRequested
                && outcome == TransportStats.Outcome.Ok && received >= BulkBytes;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && limit.IsCancellationRequested)
        {
            return false;
        }
    }

    public record Candidate(string IndexId, int Delay, int Sort, string? Country = null, bool FrozenNetwork = false, bool RussianRelay = false,
        bool SameHost = false, bool SameNetwork = false, double? TransportScore = null, bool IsUdp = false);

    /// <summary>
    /// On wired Russian ISPs TSPU's ~25-packet freeze hits TCP while leaving UDP (AmneziaWG, Hysteria2, TUIC)
    /// untouched. Prefer a UDP backup after a TCP freeze unless UDP itself failed here in the last window.
    /// </summary>
    public static bool ShouldPreferUdp(bool frozenEpisode, bool currentIsUdp, DateTime now, DateTime lastUdpFailure)
        => frozenEpisode && !currentIsUdp && now - lastUdpFailure > Window;

    /// <summary>Detour Map: a transport that passes in fewer than this share of checks on this ISP goes later.</summary>
    public const double PoorTransport = 0.5;

    private static async Task<string> CurrentKindAsync(Config config)
        => TransportStats.KindOf(await AppManager.Instance.GetProfileItem(config.IndexId));

    /// <summary>
    /// The server's host: the address, or for a custom (full JSON) profile the address of its proxy
    /// outbound. Two profiles with one host are one machine with different transports.
    /// </summary>
    public static string? ServerHost(ProfileItem? p)
    {
        if (p == null)
        {
            return null;
        }
        if (p.ConfigType != EConfigType.Custom)
        {
            return p.Address.IsNullOrEmpty() ? null : p.Address;
        }
        try
        {
            var path = File.Exists(p.Address) ? p.Address : Utils.GetConfigPath(p.Address);
            return File.Exists(path) ? CustomConfigRuleServers.ProxyHost(File.ReadAllText(path)) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Under a white list only relays on Russian IPs can work: the best of them, or null when there is none.</summary>
    public static string? PickNextUnderWhitelist(IEnumerable<Candidate> candidates, string currentId, IEnumerable<string> recentlyTried) =>
        PickNext(candidates.Where(c => c.RussianRelay), currentId, recentlyTried);

    /// <summary>Foreign sites that are open in Russia normally; all of them failing directly while ya.ru opens = white list.</summary>
    private static readonly string[] ForeignProbeUrls = ["https://www.google.com/generate_204", "https://github.com/", "https://www.wikipedia.org/"];

    private static async Task<bool> LooksLikeWhitelistAsync(CancellationToken token)
    {
        var results = await Task.WhenAll(ForeignProbeUrls.Select(u => ZapretWatchdog.ProbeInternetAsync(u, token)));
        return IsWhitelistPattern(russianOpens: true, results);
    }

    public static bool IsWhitelistPattern(bool russianOpens, IReadOnlyCollection<bool> foreignResults) =>
        russianOpens && foreignResults.Count > 0 && foreignResults.All(ok => !ok);

    /// <summary>
    /// Next server: first the same machine over another transport (REALITY → XHTTP → Hysteria2…: a frozen
    /// transport is often the only problem, and the IP stays). Then the same exit country as the current
    /// one (people pick a country for a reason: a service that only works from there), then the rest.
    /// Within that: not on a frozen hosting network, then another network (AS) than the current server's,
    /// so a freeze of one cloud isn't hit again; then ones that answered the last ping (delay &gt; 0) by
    /// delay, untested ones in list order, failed pings (delay &lt; 0) last.
    /// The current and recently tried servers are skipped.
    /// </summary>
    public static string? PickNext(IEnumerable<Candidate> candidates, string currentId, IEnumerable<string> recentlyTried,
        string? country = null, bool preferUdp = false)
    {
        var skip = new HashSet<string>(recentlyTried) { currentId };
        return candidates
            .Where(c => !skip.Contains(c.IndexId))
            .OrderBy(c => c.SameHost ? 0 : 1)
            .ThenBy(c => country != null && c.Country == country ? 0 : 1)
            .ThenBy(c => c.FrozenNetwork ? 1 : 0)
            .ThenBy(c => c.TransportScore < PoorTransport ? 1 : 0)
            .ThenBy(c => preferUdp && c.IsUdp ? 0 : 1)
            .ThenBy(c => c.SameNetwork ? 1 : 0)
            .ThenByDescending(c => c.TransportScore ?? PoorTransport)
            .ThenBy(c => c.Delay > 0 ? 0 : c.Delay == 0 ? 1 : 2)
            .ThenBy(c => c.Delay > 0 ? c.Delay : 0)
            .ThenBy(c => c.Sort)
            .Select(c => c.IndexId)
            .FirstOrDefault();
    }

    /// <summary>
    /// Downloads <see cref="BulkBytes"/> through the local proxy. Fails when no byte arrives for
    /// <see cref="StallTimeout"/> after the response started: what a freeze looks like. A failure to
    /// connect gives no bulk verdict. The small probe still determines connectivity.
    /// </summary>
    private static async Task<(TransportStats.Outcome? Outcome, long Received)> ProbeBulkAsync(CancellationToken token)
    {
        var port = AppManager.Instance.GetLocalPort(EInboundProtocol.socks);
        long received = 0;
        try
        {
            using var handler = new SocketsHttpHandler
            {
                Proxy = LocalProxyGuard.LocalProxy(port),
                UseProxy = true,
                AllowAutoRedirect = false,
                ConnectTimeout = TimeSpan.FromSeconds(8),
            };
            using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            using var headers = CancellationTokenSource.CreateLinkedTokenSource(token);
            headers.CancelAfter(TimeSpan.FromSeconds(15));
            using var resp = await client.GetAsync(BulkProbeUrl, HttpCompletionOption.ResponseHeadersRead, headers.Token);
            if (!resp.IsSuccessStatusCode || resp.Content.Headers.ContentLength is < BulkBytes)
            {
                return (null, 0); // The endpoint did not offer the requested payload.
            }
            await using var stream = await resp.Content.ReadAsStreamAsync(token);
            var buffer = new byte[16 * 1024];
            while (received < BulkBytes)
            {
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(token);
                stall.CancelAfter(StallTimeout);
                int n;
                try
                {
                    n = await stream.ReadAsync(buffer, stall.Token);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    return (BulkOutcome(received, BulkBytes), received);
                }
                if (n == 0)
                {
                    break;
                }
                received += n;
            }
            return (BulkOutcome(received, BulkBytes), received);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
        {
            return (BulkOutcome(received, BulkBytes), received);
        }
    }

    /// <summary>The body broke off after some data: a freeze. Nothing at all is a different failure.</summary>
    public static bool IsFrozen(long received, long expected) => received > 0 && received < expected;

    public static TransportStats.Outcome? BulkOutcome(long received, long expected)
        => IsFrozen(received, expected) ? TransportStats.Outcome.Frozen
            : received >= expected ? TransportStats.Outcome.Ok : null;

    private static async Task<bool> ProbeProxyAsync(CancellationToken token)
    {
        var port = AppManager.Instance.GetLocalPort(EInboundProtocol.socks);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var handler = new SocketsHttpHandler
                {
                    Proxy = LocalProxyGuard.LocalProxy(port),
                    UseProxy = true,
                    ConnectTimeout = TimeSpan.FromSeconds(8),
                };
                using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
                using var resp = await client.GetAsync(ProbeUrl, HttpCompletionOption.ResponseHeadersRead, token);
                if ((int)resp.StatusCode is >= 200 and < 400)
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
            {
                // retry once, then count as a failure
            }
        }
        return false;
    }
}
