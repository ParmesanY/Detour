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

    private async Task LoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Interval, token);
                if (!AppManager.Instance.IsRunningCore(ECoreType.sing_box))
                {
                    _detector.Reset();
                    continue;
                }
                var connections = (await ClashApiManager.Instance.GetConnections())?.connections;
                if (connections == null)
                {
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
                foreach (var c in _detector.Observe(now, connections.Select(ToSample)))
                {
                    var what = c.Host.IsNullOrEmpty() ? c.Id : c.Host;
                    var waited = IsLongWaitTarget(c.Host, c.Process) ? LongWaitStallAfter : StallAfter;
                    Logging.SaveLog($"{_tag}: {what} ({c.Process}) gets nothing back for {waited.TotalSeconds:0} s, closing it");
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
                Logging.SaveLog(_tag, ex);
            }
        }
    }

    private static Sample ToSample(ConnectionItem c)
    {
        var chains = c.chains ?? [];
        var host = c.metadata?.host.IsNullOrEmpty() == false ? c.metadata.host : c.metadata?.destinationIP;
        return new Sample(c.id ?? "", (long)c.upload, (long)c.download,
            chains.Count > 0 && !chains.Any(NotThroughVpn.Contains),
            host, Path.GetFileName(c.metadata?.processPath ?? c.metadata?.process ?? ""));
    }

    public record Sample(string Id, long Upload, long Download, bool ThroughVpn, string? Host = null, string? Process = null);

    /// <summary>Byte-counter history per connection; pure, for tests.</summary>
    public sealed class Detector
    {
        private sealed class Track
        {
            public long Up, Down, UpAtDownChange;
            public DateTime DownChangedAt, UpChangedAt;
            public DateTime? FirstUploadSinceDown;
        }

        private readonly Dictionary<string, Track> _tracks = new();
        private readonly List<DateTime> _closes = [];

        public void Reset()
        {
            _tracks.Clear();
        }

        /// <summary>Takes the current connections; returns the ones to close now.</summary>
        public List<Sample> Observe(DateTime now, IEnumerable<Sample> samples)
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
                if (!_tracks.TryGetValue(s.Id, out var t))
                {
                    _tracks[s.Id] = new Track { Up = s.Upload, Down = s.Download, UpAtDownChange = s.Upload, DownChangedAt = now, UpChangedAt = now };
                    continue;
                }
                if (s.Download != t.Down)
                {
                    t.Down = s.Download;
                    t.DownChangedAt = now;
                    t.UpAtDownChange = s.Upload;
                    t.FirstUploadSinceDown = null;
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
                var stallThreshold = IsLongWaitTarget(s.Host, s.Process) ? LongWaitStallAfter : StallAfter;
                // Measure stall duration from the first upload after the last download, NOT from DownChangedAt:
                // otherwise a pooled HTTP/2 connection that sat idle for >20 s is killed immediately when it sends a new request.
                if (t.Down >= MinDownloadBefore
                    && t.FirstUploadSinceDown is { } firstSent
                    && now - firstSent >= stallThreshold
                    && now - t.UpChangedAt <= RecentUpload
                    && sentSince is > 0 and <= MaxUploadWhileStalled
                    && _closes.Count < MaxClosesPerMinute)
                {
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
