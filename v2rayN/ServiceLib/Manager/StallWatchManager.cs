namespace ServiceLib.Manager;

/// <summary>
/// Long connection watchdog. The ISP's freeze stops a long TCP tunnel without closing it: Discord voice
/// jumps to a 5000 ms ping, a call or a game hangs until the user reconnects. With sing-box running
/// (TUN or the sing-box core) its Clash API lists every connection with byte counters; a connection
/// through the VPN whose app keeps sending small amounts while nothing has come back for
/// <see cref="StallAfter"/> is closed, so the app opens a new one at once. A bulk upload (lots of
/// bytes out, nothing expected back) doesn't count.
/// </summary>
public sealed class StallWatchManager
{
    private static readonly Lazy<StallWatchManager> _instance = new(() => new());
    public static StallWatchManager Instance => _instance.Value;
    private const string _tag = "StallWatch";

    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan StallAfter = TimeSpan.FromSeconds(20);
    /// <summary>AI/reasoning streams, persistent push channels, and proxy tunnels may legitimately wait minutes for a reply.</summary>
    public static readonly TimeSpan LongWaitStallAfter = TimeSpan.FromMinutes(3);
    /// <summary>The app must have sent something this recently: an idle connection isn't stalled.</summary>
    public static readonly TimeSpan RecentUpload = TimeSpan.FromSeconds(10);

    private static readonly string[] LongWaitHostSuffixes =
    [
        "googleapis.com",
        "antigravity.google",
        "gemini.google.com",
        "aistudio.google.com",
        "anthropic.com",
        "claude.ai",
        "openai.com",
        "chatgpt.com",
        "push.services.mozilla.com",
        "wns.windows.com",
        "mtalk.google.com",
    ];

    private static readonly HashSet<string> LongWaitProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "TgWsProxy.exe",
        "ag_dns.exe",
        "language_server.exe",
        "language_server_windows_x64.exe",
        "language_server_windows_arm64.exe",
    };

    public static bool IsLongWaitTarget(string? host, string? process)
    {
        if (!string.IsNullOrEmpty(process) && LongWaitProcesses.Contains(process))
        {
            return true;
        }
        if (string.IsNullOrEmpty(host))
        {
            return false;
        }
        host = host.TrimEnd('.');
        foreach (var suffix in LongWaitHostSuffixes)
        {
            if (host.Equals(suffix, StringComparison.OrdinalIgnoreCase)
                || host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
    public const long MinDownloadBefore = 2048;
    public const long MaxUploadWhileStalled = 16 * 1024;
    public const int MaxClosesPerMinute = 5;
    private static readonly TimeSpan NoticeEvery = TimeSpan.FromMinutes(10);

    private static readonly HashSet<string> NotThroughVpn = new(StringComparer.OrdinalIgnoreCase)
    {
        Global.DirectTag, Global.BlockTag, "dns-out", "dns",
    };

    private CancellationTokenSource? _cts;
    private readonly Detector _detector = new();
    private readonly SemaphoreSlim _poll = new(1, 1);
    private ConnectionProgress? _owner;
    private int _network;

    /// <summary>Every poll's connections (worker thread), for other watchers (SiteAutoFixManager): one poll for all.</summary>
    public event Action<DateTime, IReadOnlyList<ConnectionItem>>? ConnectionsPolled;
    private DateTime _lastNotice = DateTime.MinValue;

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

    private static bool Current(ConnectionProgress? progress, int network)
    {
        var core = CoreManager.Instance;
        return progress == core.Progress && core.ChecksConnected && progress?.Phase == ConnectionProgress.Stage.Checking
            && progress.Profile == AppManager.Instance.Config.IndexId && !core.HasCoreDied && !KillSwitchManager.Instance.IsEngaged
            && !NetworkResumeManager.Instance.IsRecovering && network == NetworkResumeManager.Instance.NetworkGeneration;
    }

    internal async Task<bool> RecheckAsync(CancellationToken token)
    {
        var progress = CoreManager.Instance.Progress;
        var network = NetworkResumeManager.Instance.NetworkGeneration;
        return progress?.Tun == true && await PollAsync(progress, network, token) != null;
    }

    private async Task<List<ConnectionItem>?> PollAsync(ConnectionProgress progress, int network, CancellationToken token)
    {
        await _poll.WaitAsync(token);
        try
        {
            if (!Current(progress, network)) return null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(Interval);
            var connections = (await ClashApiManager.Instance.GetConnections(timeout.Token))?.connections;
            token.ThrowIfCancellationRequested();
            if (!Current(progress, network)) return null;
            var apps = CoreManager.Instance.Apps;
            if (connections == null || !progress.Tun) apps.Reset(disconnect: !progress.Tun);
            else apps.Observe(connections, progress, new SocketOwners().Resolve, () => Current(progress, network));
            return Current(progress, network) ? connections : null;
        }
        finally { _poll.Release(); }
    }

    private async Task LoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Interval, token);
                var core = CoreManager.Instance;
                var progress = core.Progress;
                var network = NetworkResumeManager.Instance.NetworkGeneration;
                if (!AppManager.Instance.IsRunningCore(ECoreType.sing_box) || !Current(progress, network))
                {
                    _detector.Reset();
                    core.Apps.Reset();
                    continue;
                }
                if (_owner != progress || _network != network)
                {
                    _detector.Reset();
                    _owner = progress;
                    _network = network;
                }
                var connections = await PollAsync(progress!, network, token);
                if (connections == null)
                {
                    _detector.Reset();
                    continue;
                }
                var now = DateTime.Now;
                try
                {
                    ConnectionsPolled?.Invoke(now, connections);
                }
                catch (Exception ex)
                {
                    Logging.SaveLog(_tag, ex);
                }
                void Signal(Sample s)
                {
                    if (progress != null && network == NetworkResumeManager.Instance.NetworkGeneration
                        && core.CanCheck(progress) && AppManager.Instance.Config.TunModeItem.EnableTun)
                        SignalGroup(progress.Groups, s, now);
                }
                var pause = SwitchPause.Instance.Current;
                var samples = connections.Where(c => !pause.Held && core.Apps.CanClose(c.id ?? "")).Select(ToSample);
                foreach (var c in _detector.Observe(now, samples, Signal))
                {
                    if (token.IsCancellationRequested || !Current(progress, network) || SwitchPause.Instance.Current != pause
                        || !core.Apps.CanClose(c.Id)) break;
                    var what = c.Host.IsNullOrEmpty() ? c.Id : c.Host;
                    var waited = IsLongWaitTarget(c.Host, c.Process) ? LongWaitStallAfter : StallAfter;
                    Logging.SaveLog($"{_tag}: no response for {waited.TotalSeconds:0} s, closing connection");
                    await ClashApiManager.Instance.CloseConnection(c.Id);
                    if (now - _lastNotice > NoticeEvery)
                    {
                        _lastNotice = now;
                        NoticeManager.Instance.Enqueue(string.Format(AppText.StallWatchClosed, what));
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                CoreManager.Instance.Apps.Reset();
                _detector.Reset();
                Logging.SaveLog(_tag, ex);
            }
        }
    }

    internal static Sample ToSample(ConnectionItem c)
    {
        var chains = c.chains ?? [];
        var host = c.metadata?.host?.TrimEnd('.');
        var sniff = c.metadata?.sniffHost?.TrimEnd('.');
        if (string.IsNullOrEmpty(host)) host = string.IsNullOrEmpty(sniff) ? c.metadata?.destinationIP : sniff;
        return new Sample(c.id ?? "", (long)c.upload, (long)c.download,
            chains.Count > 0 && !chains.Any(NotThroughVpn.Contains),
            host, Path.GetFileName(c.metadata?.processPath ?? c.metadata?.process ?? ""))
        {
            Start = c.start,
            MainHttps = c.metadata is { network: "tcp", destinationPort: "443" }
                && (string.IsNullOrEmpty(sniff) || sniff.Equals(host, StringComparison.OrdinalIgnoreCase))
                && chains.Contains(Global.ProxyTag)
                && chains.All(t => t == Global.ProxyTag || t.StartsWith(ZapretWatchdog.SelectorPrefix, StringComparison.Ordinal))
        };
    }

    public record Sample(string Id, long Upload, long Download, bool ThroughVpn, string? Host = null, string? Process = null)
    {
        internal DateTime Start { get; init; }
        internal bool MainHttps { get; init; }
    }

    internal static bool SignalGroup(IReadOnlyList<ServiceBalancer.Group> groups, Sample sample, DateTime now)
    {
        if (!sample.ThroughVpn || !sample.MainHttps || string.IsNullOrEmpty(sample.Id) || string.IsNullOrEmpty(sample.Host)
            || IsLongWaitTarget(sample.Host, sample.Process)) return false;
        var host = sample.Host.TrimEnd('.');
        bool Matches(string service) => ConnectionPresets.Services.Any(p => p.Id == service
            && p.Domains.Any(d => SiteAutoFixPolicy.MatchesDomain(d, host) == true));
        var scope = Matches("youtube") ? CheckScope.Video
            : Matches("spotify") || Matches("openai") || host.Equals("speed.cloudflare.com", StringComparison.OrdinalIgnoreCase)
                ? CheckScope.Web : CheckScope.None;
        if (scope == CheckScope.None) return false;
        ServiceBalancer.Group? match = null;
        foreach (var group in groups)
        {
            if (group.Scope != CheckScope.Combined && group.Scope != scope) continue;
            if (match != null) return false;
            match = group;
        }
        return match?.SignalStall(sample.Id, now) == true;
    }

    /// <summary>Byte-counter history per connection; pure, for tests.</summary>
    public sealed class Detector
    {
        private sealed class Track
        {
            public DateTime Start;
            public long Up, Down, UpAtDownChange;
            public DateTime DownChangedAt, UpChangedAt;
            public DateTime? FirstUploadSinceDown;
            public bool Signaled;
        }

        private readonly Dictionary<string, Track> _tracks = new();
        private readonly List<DateTime> _closes = [];

        public void Reset()
        {
            _tracks.Clear();
        }

        /// <summary>Takes the current connections; returns the ones to close now.</summary>
        public List<Sample> Observe(DateTime now, IEnumerable<Sample> samples, Action<Sample>? signal = null)
        {
            var result = new List<Sample>();
            var seen = new HashSet<string>();
            _closes.RemoveAll(t => now - t > TimeSpan.FromMinutes(1));
            foreach (var s in samples)
            {
                if (s.Id.Length == 0 || !s.ThroughVpn)
                {
                    continue;
                }
                seen.Add(s.Id);
                if (!_tracks.TryGetValue(s.Id, out var t) || s.Start != t.Start || s.Upload < t.Up || s.Download < t.Down)
                {
                    _tracks[s.Id] = new Track { Start = s.Start, Up = s.Upload, Down = s.Download, UpAtDownChange = s.Upload, DownChangedAt = now, UpChangedAt = now };
                    continue;
                }
                if (s.Download != t.Down)
                {
                    t.Down = s.Download;
                    t.DownChangedAt = now;
                    t.UpAtDownChange = s.Upload;
                    t.FirstUploadSinceDown = null;
                    t.Signaled = false;
                }
                if (s.Upload != t.Up)
                {
                    if (s.Upload > t.Up && t.FirstUploadSinceDown is null)
                    {
                        t.FirstUploadSinceDown = now;
                    }
                    t.Up = s.Upload;
                    t.UpChangedAt = now;
                }

                var sentSince = t.Up - t.UpAtDownChange;
                var longWait = IsLongWaitTarget(s.Host, s.Process);
                var stallThreshold = longWait ? LongWaitStallAfter : StallAfter;
                // Measure stall duration from the first upload after the last download, NOT from DownChangedAt:
                // otherwise a pooled HTTP/2 connection that sat idle for >20 s is killed immediately when it sends a new request.
                if (t.Down >= MinDownloadBefore
                    && t.FirstUploadSinceDown is { } firstSent
                    && now - t.UpChangedAt <= RecentUpload
                    && sentSince is > 0 and <= MaxUploadWhileStalled)
                {
                    // A hint only starts a group check. It never advances the close deadline.
                    if (!longWait && !t.Signaled && t.UpChangedAt > firstSent && now - firstSent >= Interval * 2)
                    {
                        t.Signaled = true;
                        signal?.Invoke(s);
                    }
                    if (now - firstSent < stallThreshold || _closes.Count >= MaxClosesPerMinute) continue;
                    _closes.Add(now);
                    _tracks.Remove(s.Id);
                    result.Add(s);
                }
            }
            foreach (var gone in _tracks.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                _tracks.Remove(gone);
            }
            return result;
        }
    }
}
