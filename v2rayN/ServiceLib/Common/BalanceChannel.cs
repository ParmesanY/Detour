using System.Buffers.Binary;
using System.Net.Http;

namespace ServiceLib.Common;

/// <summary>One session-only authenticated loopback inbound for HTTPS checks and the Xray routing RPC.</summary>
internal sealed class BalanceChannel
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(10);
    private readonly Dictionary<(string Tag, bool Group), string> _users = [];
    private readonly string _password = Guid.NewGuid().ToString("N");
    private readonly string _inbound = "detour-check-" + Guid.NewGuid().ToString("N");
    private readonly Dictionary<string, string?> _observed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Uri _proxy;
    internal int Port => _proxy.Port;

    internal BalanceChannel()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _proxy = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}");
    }

    internal void Configure(JsonObject root, JsonArray inbounds, JsonArray rules, IEnumerable<ServiceBalancer.Group> groups)
    {
        var prefix = _inbound;
        var api = prefix + "-rpc";
        // No API listener. Only the authenticated control user on this inbound can reach the API tag.
        root["api"] = new JsonObject { ["tag"] = api, ["services"] = new JsonArray("RoutingService") };
        var accounts = new JsonArray();
        inbounds.Add(new JsonObject
        {
            ["tag"] = prefix, ["listen"] = "127.0.0.1", ["port"] = _proxy.Port, ["protocol"] = "http",
            ["settings"] = new JsonObject { ["accounts"] = accounts }
        });
        void Bind(string tag, bool group)
        {
            var user = "check" + _users.Count;
            if (!_users.TryAdd((tag, group), user)) return;
            accounts.Add(new JsonObject { ["user"] = user, ["pass"] = _password });
            rules.Insert(0, new JsonObject
            {
                ["type"] = "field", ["inboundTag"] = new JsonArray(prefix), ["user"] = new JsonArray(user),
                [group ? "balancerTag" : "outboundTag"] = tag
            });
        }
        Bind(api, false);
        foreach (var group in groups)
        {
            Bind(group.Tag, true);
            foreach (var tag in group.Candidates) Bind(tag, false);
        }
    }

    // Only the private check inbound and the exact targets of the current native probe count.
    // Groups have disjoint target hosts. Missing or mixed evidence never identifies a node.
    internal void ObserveAccess(string line)
    {
        if (ReadExit(line, _inbound) is not { } exit) return;
        lock (_observed)
        {
            if (_observed.TryGetValue(exit.Host, out var previous))
                _observed[exit.Host] = previous == null || previous == exit.Tag ? exit.Tag : "";
        }
    }

    internal static (string Host, string Tag)? ReadExit(string line, string inbound)
    {
        const string accepted = " accepted ";
        var start = line.IndexOf(accepted, StringComparison.Ordinal);
        if (start < 0 || !line.Contains(inbound, StringComparison.Ordinal)) return null;
        start += accepted.Length;
        // Xray's HTTP CONNECT listener logs //host:443. SOCKS-style records use tcp:host:443.
        if (line.AsSpan(start).StartsWith("//")) start += 2;
        else if (line.AsSpan(start).StartsWith("tcp:")) start += 4;
        else return null;
        var end = line.IndexOf(":443 [", start, StringComparison.Ordinal);
        if (end <= start || !line.AsSpan(end + 6).StartsWith(inbound, StringComparison.Ordinal)) return null;
        var arrow = end + 6 + inbound.Length;
        if (!line.AsSpan(arrow).StartsWith(" -> ") && !line.AsSpan(arrow).StartsWith(" >> ")) return null;
        var close = line.IndexOf(']', arrow + 4);
        return close > arrow + 4 ? (line[start..end], line[(arrow + 4)..close]) : null;
    }

    internal async Task<int> MeasureAsync(ServiceBalancer.Group group, string? candidate, CancellationToken token)
    {
        var user = candidate == null ? _users[(group.Tag, true)] : _users[(candidate, false)];
        var fresh = candidate != null ? group.AllDown || group.Request != null : group.Request?.Verifying == true;
        using var client = new HttpClient(new SocketsHttpHandler
        {
            Proxy = new WebProxy(_proxy) { Credentials = new NetworkCredential(user, _password) },
            AllowAutoRedirect = false,
            UseCookies = false,
            // Staged and repeated probes must not reuse a proxy connection that is already closing.
            PooledConnectionLifetime = fresh ? TimeSpan.Zero : Timeout.InfiniteTimeSpan,
            MaxResponseDrainSize = 0
        });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/142.0");
        var hosts = candidate == null && group.Pinned == null
            ? group.Targets.Select(t => new Uri(t.Url).Host).ToArray() : null;
        if (hosts != null)
            lock (_observed)
                foreach (var host in hosts) _observed[host] = null;
        try
        {
            return await MeasureTargetsAsync(client, group, candidate != null, token).ConfigureAwait(false);
        }
        finally
        {
            if (hosts != null)
            {
                lock (_observed)
                {
                    var tag = _observed[hosts[0]];
                    group.Observed = tag != null && group.Candidates.Contains(tag) && hosts.All(h => _observed[h] == tag)
                        ? tag : null;
                    foreach (var host in hosts) _observed.Remove(host);
                }
            }
        }
    }

    internal static async Task<int> MeasureTargetsAsync(HttpClient client, ServiceBalancer.Group group,
        bool candidate, CancellationToken token)
    {
        var first = candidate ? group.ProbeFirst : -1;
        var timing = candidate || group.Selecting ? null : group.Timing;
        var started = Stopwatch.GetTimestamp();
        async Task<(CheckFailure Failure, bool Interrupted)> Probe(int index, TimeSpan? budget = null)
        {
            if (group.Deferred(index, DateTimeOffset.UtcNow) is { } wait)
                return (wait.Reason, false);
            var result = await ReadAsync(client, group.Targets[index], token, group.Session,
                (failure, until) => group.Defer(index, failure, until), budget).ConfigureAwait(false);
            if (result.Failure == CheckFailure.None && !token.IsCancellationRequested) timing?.Route();
            return result;
        }

        // A reserve that misses the same sole target cannot improve the live route.
        token.ThrowIfCancellationRequested();
        var checks = new Task<(CheckFailure Failure, bool Interrupted)>[group.Targets.Length];
        if (first >= 0)
        {
            checks[first] = Probe(first);
            var result = await checks[first].ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (result.Failure != CheckFailure.None) return 0;
        }
        // From 0/5 a reserve needs at least two successes. Start the last request as soon as one passes.
        var staged = candidate && group.AllDown && group.DeferredMask == 0;
        for (int i = 0; i < checks.Length - (staged ? 1 : 0); i++)
            if (i != first) checks[i] = Probe(i);
        if (staged)
        {
            var initial = checks[..^1];
            await foreach (var done in Task.WhenEach(initial).ConfigureAwait(false))
            {
                if (token.IsCancellationRequested || !done.IsCompletedSuccessfully || done.Result.Failure != CheckFailure.None) continue;
                checks[^1] = Probe(checks.Length - 1);
                break;
            }
            if (checks[^1] == null)
            {
                await Task.WhenAll(initial).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                group.Session?.SkippedLastTarget();
                return 0;
            }
        }
        var results = await Task.WhenAll(checks).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        // A reserve and its confirmation share one retry. A partial live response still requires rollback.
        if (group.Request is { } request && (candidate || request.Verifying) && !group.CheckOnly && !group.Held
            && results.Count(r => r.Failure != CheckFailure.None) == 1)
        {
            var missing = Array.FindIndex(results, r => r.Failure == CheckFailure.Transport
                || candidate && r.Failure == CheckFailure.Incomplete);
            var left = ProbeTimeout - Stopwatch.GetElapsedTime(started);
            if (missing >= 0 && left > TimeSpan.Zero && request.TryRepeatProbe())
            {
                group.Session?.Record(CheckEvent.AppProbeRetry, app: request.Number, scope: group.Scope);
                if (candidate) results[missing] = await Probe(missing, left).ConfigureAwait(false);
                // Never combine successes from different live passes to justify a switch.
                else results = await Task.WhenAll(Enumerable.Range(0, results.Length).Select(i => Probe(i, left))).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
            }
        }
        if (!candidate)
        {
            group.Interrupted = results.Any(r => r.Interrupted);
            group.Errors = results.Select(r => r.Failure).ToArray();
        }
        int mask = 0;
        for (int i = 0; i < results.Length; i++)
            if (results[i].Failure == CheckFailure.None) mask |= 1 << i;
        return mask;
    }

    internal static async Task<int> CheckAsync(HttpClient client, ServiceBalancer.Target target, int bit,
        CancellationToken token, Action? incomplete = null)
    {
        var result = await ReadAsync(client, target, token, null).ConfigureAwait(false);
        if (result.Interrupted) incomplete?.Invoke();
        return result.Failure == CheckFailure.None ? bit : 0;
    }

    internal static async Task<(CheckFailure Failure, bool Interrupted)> ReadAsync(HttpClient client,
        ServiceBalancer.Target target, CancellationToken token, CheckSession? session,
        Action<CheckFailure, DateTimeOffset>? defer = null, TimeSpan? budget = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(budget ?? ProbeTimeout);
        bool headers = false;
        try
        {
            using var response = await client.GetAsync(target.Url, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
                .ConfigureAwait(false);
            var now = DateTimeOffset.UtcNow;
            var retry = response.Headers.RetryAfter;
            var requested = retry?.Delta ?? retry?.Date - now;
            var pause = response.Headers.TryGetValues("cf-mitigated", out var values)
                && values.Contains("challenge", StringComparer.OrdinalIgnoreCase) ? CheckFailure.Challenge
                : response.StatusCode == HttpStatusCode.TooManyRequests ? CheckFailure.RateLimit
                : response.StatusCode == HttpStatusCode.ServiceUnavailable && retry != null ? CheckFailure.RetryLater
                : CheckFailure.None;
            if (pause != CheckFailure.None)
            {
                var seconds = Math.Clamp(requested?.TotalSeconds ?? 300, 5, 3600);
                defer?.Invoke(pause, now.AddSeconds(seconds));
                return (pause, false);
            }
            if (response.StatusCode != HttpStatusCode.OK) return (CheckFailure.Http, false);
            if (response.Content.Headers.ContentType?.MediaType is not string type) return (CheckFailure.Content, false);
            var matches = target.MediaType.EndsWith('/')
                ? type.StartsWith(target.MediaType, StringComparison.OrdinalIgnoreCase)
                : type.Equals(target.MediaType, StringComparison.OrdinalIgnoreCase);
            if (!matches) return (CheckFailure.Content, false);
            headers = true;
            await using var body = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            var buffer = new byte[8192];
            int remaining = target.Bytes;
            while (remaining > 0)
            {
                var n = await body.ReadAsync(buffer.AsMemory(0, Math.Min(remaining, buffer.Length)), deadline.Token)
                    .ConfigureAwait(false);
                if (n == 0) return (CheckFailure.Incomplete, true);
                session?.Received(n);
                remaining -= n;
            }
            return (CheckFailure.None, false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or SocketException or OperationCanceledException or TimeoutException)
        {
            token.ThrowIfCancellationRequested();
            if (ex is OperationCanceledException or TimeoutException || deadline.IsCancellationRequested)
                return (CheckFailure.Timeout, headers);
            if (ex is HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } ||
                ex.GetBaseException() is SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain })
                return (CheckFailure.Dns, headers);
            return (headers ? CheckFailure.Incomplete : CheckFailure.Transport, headers);
        }
    }

    // Tunnel h2c over authenticated CONNECT to Xray's internal API outbound. No public admin socket.
    private async ValueTask<Stream> OpenControlAsync(SocketsHttpConnectionContext _, CancellationToken token)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(IPAddress.Loopback, _proxy.Port, token).ConfigureAwait(false);
            var stream = new NetworkStream(socket, ownsSocket: true);
            var auth = Convert.ToBase64String(Encoding.ASCII.GetBytes("check0:" + _password));
            var request = $"CONNECT 127.0.0.1:1 HTTP/1.1\r\nHost: 127.0.0.1:1\r\nProxy-Authorization: Basic {auth}\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(request), token).ConfigureAwait(false);
            await ReadConnectResponseAsync(stream, token).ConfigureAwait(false);
            return stream;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    internal static async ValueTask ReadConnectResponseAsync(Stream stream, CancellationToken token)
    {
        // Xray's first HTTP/2 SETTINGS frame can arrive in the same read as the CONNECT response.
        var head = new byte[2048];
        for (int i = 0; i < head.Length; i++)
        {
            if (await stream.ReadAsync(head.AsMemory(i, 1), token).ConfigureAwait(false) == 0) break;
            if (!head.AsSpan(0, i + 1).EndsWith("\r\n\r\n"u8)) continue;
            if (head.AsSpan(0, i + 1).StartsWith("HTTP/1.1 200 "u8)) return;
            break;
        }
        throw new IOException("Routing channel unavailable");
    }

    internal async Task SelectAsync(ServiceBalancer.Group group, string? candidate, CancellationToken token)
    {
        if (candidate != null && !group.Candidates.Contains(candidate)) throw new ArgumentException(nameof(candidate));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        using var client = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false, ConnectCallback = OpenControlAsync, AllowAutoRedirect = false
        });
        // Xray OverrideBalancerTargetRequest contains two protobuf strings. BinaryWriter.Write(string)
        // writes the UTF-8 byte length as a varint. The 5-byte prefix is the uncompressed gRPC envelope.
        using var data = new MemoryStream();
        data.Position = 5;
        using (var fields = new BinaryWriter(data, Encoding.UTF8, leaveOpen: true))
        {
            fields.Write((byte)0x0a);
            fields.Write(group.Tag);
            fields.Write((byte)0x12);
            fields.Write(candidate ?? "");
        }
        var frame = data.ToArray();
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1), frame.Length - 5);
        using var request = new HttpRequestMessage(HttpMethod.Post,
            "http://127.0.0.1/xray.app.router.command.RoutingService/OverrideBalancerTarget")
        {
            Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new ByteArrayContent(frame)
        };
        request.Headers.TE.ParseAdd("trailers");
        request.Content.Headers.ContentType = new("application/grpc");
        using var response = await client.SendAsync(request, deadline.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode || !response.TrailingHeaders.TryGetValues("grpc-status", out var status)
            || status.SingleOrDefault() != "0") throw new IOException("Balancer update rejected");
    }
}
