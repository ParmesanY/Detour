namespace ServiceLib.Services;

internal sealed record QualityNetwork(string? Link, string Key, int Generation)
{
    internal static QualityNetwork Read(QualityHistory history, int label)
    {
        var generation = NetworkResumeManager.Instance.NetworkGeneration;
        var link = NetworkResumeManager.PhysicalLink(out _);
        // Opening a comparison must not send an ARP request or contact a remote service.
        var id = label == 0 ? NetworkProfiles.Current(probeGateway: false)?.Key : "manual:" + label;
        var key = id == null ? "session:" + history.Key(link, NetworkResumeManager.Instance.LinkRevision.ToString()) : history.Key(id);
        return new(link, key, generation);
    }

    internal bool SessionOnly => Key.StartsWith("session:", StringComparison.Ordinal);

    internal bool Unchanged => Link != null && Generation == NetworkResumeManager.Instance.NetworkGeneration
        && !NetworkResumeManager.Instance.IsRecovering && !NetworkResumeManager.Instance.MissingLink
        && Link == NetworkResumeManager.PhysicalLink(out _);
}

internal static class QualityProbe
{
    internal const int Bytes = 1_000_000;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(4);
    internal static bool Supported(ProfileItem p) => !string.IsNullOrWhiteSpace(p.IndexId)
        && p.ConfigType is not (EConfigType.Custom or EConfigType.Outbound) && !p.ConfigType.IsComplexType()
        && p.Port is > 0 and <= 65535 && !string.IsNullOrWhiteSpace(p.Address);

    internal static QualitySeries Series(QualityHistory history, QualityNetwork network, ProfileItem profile,
        ECoreType core, bool download, string url) => new(network.Key, history.Server(profile, core),
            history.Key(download ? "proxy-get-1MB-v1" : "proxy-headers-v1", url));

    internal static HttpClient Client(int port)
    {
        var handler = HttpClientHelper.CreateProxySocketsHttpHandler(port);
        handler.AllowAutoRedirect = false;
        handler.MaxResponseDrainSize = 0;
        handler.ConnectTimeout = Timeout;
        return new HttpClient(handler);
    }

    internal static async Task<int> ReplyAsync(HttpClient client, string url, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(Timeout);
        try
        {
            var start = Stopwatch.GetTimestamp();
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            token.ThrowIfCancellationRequested();
            var expect204 = url.EndsWith("/generate_204", StringComparison.Ordinal)
                && Global.SpeedPingTestUrls.Contains(url, StringComparer.OrdinalIgnoreCase);
            if (!response.IsSuccessStatusCode || expect204 && response.StatusCode != HttpStatusCode.NoContent) return 0;
            return Math.Max(1, (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            return 0;
        }
    }

    internal static async Task<double> DownloadAsync(HttpClient client, string url, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Range = new(0, Bytes - 1);
            var start = Stopwatch.GetTimestamp();
            using var reply = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (reply.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.PartialContent)
                || reply.Content.Headers.ContentEncoding.Count > 0
                || reply.Content.Headers.ContentLength is < Bytes
                || reply.Content.Headers.ContentType?.MediaType == "text/html") return 0;
            await using var stream = await reply.Content.ReadAsStreamAsync(limit.Token);
            var buffer = new byte[16384];
            for (int left = Bytes; left > 0;)
            {
                var count = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(left, buffer.Length)), limit.Token);
                if (count == 0) return 0;
                left -= count;
            }
            token.ThrowIfCancellationRequested();
            return 8d / Math.Max(0.000001, Stopwatch.GetElapsedTime(start).TotalSeconds);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            return 0;
        }
    }

    internal static async Task<QualityBatch> MeasureAsync(HttpClient client, QualitySeries series,
        string url, bool download, Action progress, CancellationToken token)
    {
        if (download)
        {
            var started = DateTimeOffset.UtcNow;
            var speed = await DownloadAsync(client, url, token);
            if (NetworkResumeManager.IsSleepGap(TimeSpan.FromSeconds(15), DateTimeOffset.UtcNow - started))
                throw new OperationCanceledException();
            progress();
            return new(series, DateTimeOffset.UtcNow, [], speed);
        }
        var replies = new int[QualityStats.Attempts];
        for (int i = 0; i < replies.Length; i++)
        {
            if (i > 0) await Task.Delay(150, token);
            var start = DateTimeOffset.UtcNow;
            replies[i] = await ReplyAsync(client, url, token);
            if (NetworkResumeManager.IsSleepGap(Timeout, DateTimeOffset.UtcNow - start))
                throw new OperationCanceledException();
            progress();
        }
        return new(series, DateTimeOffset.UtcNow, replies);
    }

    internal static async Task<QualityBatch[]> RunAsync(QualityHistory history, QualityNetwork network,
        ProfileItem[] profiles, string url, bool download, IProgress<int> progress, CancellationToken token)
    {
        if (profiles.Length is < 2 or > 4 || profiles.Any(p => !Supported(p))
            || profiles.DistinctBy(p => p.IndexId).Count() != profiles.Length
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            || !string.IsNullOrEmpty(uri.UserInfo)) throw new ArgumentException();
        var runs = new List<QualityBatch>();
        var completed = 0;
        void Check()
        {
            token.ThrowIfCancellationRequested();
            if (!network.Unchanged) throw new OperationCanceledException();
        }
        Check();
        var items = profiles.Select((p, i) => new ServerTestItem
        {
            IndexId = p.IndexId, Profile = p, Address = p.Address, Port = p.Port, ConfigType = p.ConfigType,
            CoreType = AppManager.Instance.GetCoreType(p, p.ConfigType), QueueNum = i
        });
        foreach (var group in items.GroupBy(item => item.CoreType))
        {
            Check();
            var batch = group.ToList();
            var file = string.Format(Global.CoreSpeedtestConfigFileName, Utils.GetGuid(false));
            try
            {
                using var process = await CoreManager.Instance.LoadCoreConfigSpeedtest(batch, file)
                    ?? throw new InvalidOperationException();
                try
                {
                    async Task<QualityBatch> Measure(ServerTestItem item)
                    {
                        using var ready = CancellationTokenSource.CreateLinkedTokenSource(token);
                        ready.CancelAfter(Global.LocalFetch);
                        if (!item.AllowTest || item.Port <= 0 || !await CoreManager.WaitForSocksPortAsync(item.Port, ready.Token))
                        {
                            token.ThrowIfCancellationRequested();
                            throw new InvalidOperationException();
                        }
                        Check();
                        var series = Series(history, network, item.Profile, group.Key, download, url);
                        using var client = Client(item.Port);
                        return await MeasureAsync(client, series, url, download,
                            () =>
                            {
                                int n = Interlocked.Increment(ref completed);
                                if (download || n % 6 == 0) Check();
                                progress.Report(n);
                            }, token);
                    }
                    // Downloads must not compete with each other for the user's bandwidth.
                    if (download)
                        foreach (var item in batch) runs.Add(await Measure(item));
                    else runs.AddRange(await Task.WhenAll(batch.Select(Measure)));
                    if (process.HasExited) throw new InvalidOperationException();
                }
                finally { await process.StopAsync(); }
            }
            finally { File.Delete(Utils.GetBinConfigPath(file)); }
        }
        Check();
        // A shared loss of connectivity is inconclusive, not a failure of each server.
        return runs.Any(r => r.Mbps > 0 || r.Replies.Any(t => t > 0)) ? runs.ToArray() : [];
    }
}
