namespace ServiceLib.Manager;

public enum ProbeStage { LocalProxy, Tunnel, Headers, Body, HttpError, Complete }
internal enum ServiceEndpoint { Thumbnails, Video, Gateway, Attachments, Media }

/// <summary>Elapsed times are cumulative from the same clock. No URLs, response text or server names.</summary>
public sealed record ServiceProbeResult(ProbeStage Stage, TimeSpan Total, bool TimedOut = false,
    TimeSpan? ProxyReady = null, TimeSpan? TlsReady = null, TimeSpan? HeadersReady = null,
    int? StatusCode = null, int BytesRead = 0, int? ExitNumber = null)
{
    internal IReadOnlyList<(ServiceEndpoint Endpoint, ServiceProbeResult Reply)> Parts { get; init; } = [];

    public ServiceHealth Health => Stage switch
    {
        ProbeStage.LocalProxy => ServiceHealth.CoreOffline,
        ProbeStage.Complete => ServiceHealth.Working,
        _ => ServiceHealth.Unavailable,
    };
}

/// <summary>One HTTPS sample over the actual local SOCKS connection, with no direct fallback.</summary>
internal static class ServiceProbe
{
    private sealed class Attempt(string host)
    {
        public string Host => host;
        public readonly DateTime Started = DateTime.UtcNow;
        public int ExitNumber;
    }

    private static readonly ConcurrentDictionary<int, Attempt> Active = new();
    private static readonly Dictionary<string, int> Exits = [];

    // Correlate only the probe's local source port and exact destination. A shared
    // service domain alone can also belong to the user's browser.
    private static void RecordExit(int port, string? host, string tag)
    {
        if (!Active.TryGetValue(port, out var attempt) ||
            !attempt.Host.Equals(host, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(tag)
            || tag is Global.ProxyTag or Global.DirectTag or Global.BlockTag or Global.RecordsTag
                or Global.ZapretOutboundRemarks or Global.WarpOutboundRemarks or "proxy-auto"
            || ServiceServerResolver.IsList(tag)) return;

        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(tag)));
        lock (Exits)
        {
            if (!Exits.TryGetValue(key, out var number))
            {
                if (Exits.Count >= 512) return;
                Exits.Add(key, number = Exits.Count + 1);
            }
            Interlocked.CompareExchange(ref attempt.ExitNumber, number, 0);
        }
    }

    // Only consume access events already produced by the core. Never turn on access logging.
    internal static void ObserveAccess(string? message)
    {
        if (Active.IsEmpty || string.IsNullOrEmpty(message)) return;
        const string prefix = "127.0.0.1:";
        const string separator = " accepted tcp:";
        var start = message.IndexOf(prefix, StringComparison.Ordinal);
        if (start < 0) return;
        start += prefix.Length;
        var end = message.IndexOf(separator, start, StringComparison.Ordinal);
        if (end < 0 || !int.TryParse(message.AsSpan(start, end - start), out var port)
            || !Active.ContainsKey(port)) return;
        var hostStart = end + separator.Length;
        var hostEnd = message.IndexOf(":443 [", hostStart, StringComparison.Ordinal);
        if (hostEnd < 0) return;
        var close = message.IndexOf(']', hostEnd);
        if (close < 0) return;
        var route = message.AsSpan(hostEnd + 6, close - hostEnd - 6);
        var arrow = route.IndexOf(" -> ", StringComparison.Ordinal);
        if (arrow < 0) arrow = route.IndexOf(" >> ", StringComparison.Ordinal);
        if (arrow >= 0)
            RecordExit(port, message[hostStart..hostEnd], route[(arrow + 4)..].ToString());
    }

    internal static void ObserveConnection(ConnectionItem item)
    {
        if (Active.IsEmpty || item.metadata is not { sourceIP: Global.Loopback, destinationPort: "443" } m
            || !int.TryParse(m.sourcePort, out var port) || !Active.TryGetValue(port, out var attempt)
            || item.start.ToUniversalTime() < attempt.Started
            || item.chains is not { Count: > 0 } tags) return;
        var tag = tags.FirstOrDefault(t => t != "proxy-auto" && (t.StartsWith("proxy-", StringComparison.Ordinal)
            || t.Contains("-proxy-", StringComparison.Ordinal) || t.StartsWith(ServiceServerResolver.TagPrefix, StringComparison.Ordinal)));
        if (tag != null) RecordExit(port, string.IsNullOrEmpty(m.host) ? m.sniffHost : m.host, tag);
    }

    // Only the built-in targets may be contacted. A media endpoint reply says nothing about playback.
    internal static async Task<ServiceProbeResult> DetailsAsync(string id,
        Func<string, string, Task<ServiceProbeResult>> probe)
    {
        var preset = ConnectionPresets.Services.Single(p => p.Id == id);
        var home = probe(SiteCheckManager.ServiceProbeHost(preset), "/");
        ServiceEndpoint[] endpoints = id switch
        {
            "youtube" => [ServiceEndpoint.Thumbnails, ServiceEndpoint.Video],
            "discord" => [ServiceEndpoint.Gateway, ServiceEndpoint.Attachments, ServiceEndpoint.Media],
            _ => [],
        };
        var parts = endpoints.Select((_, i) =>
        {
            var uri = new Uri(preset.ProbeUrls![i + 1]);
            return probe(uri.Host, uri.AbsolutePath);
        });
        var replies = await Task.WhenAll(parts.Prepend(home));
        return replies[0] with { Parts = endpoints.Zip(replies.Skip(1)).ToArray() };
    }

    internal static async Task<ServiceProbeResult> RunAsync(string host, int port, TimeSpan timeout,
        CancellationToken ct, SocketsHttpHandler? handler = null, string path = "/")
    {
        ct.ThrowIfCancellationRequested();
        var clock = Stopwatch.StartNew();
        var attempt = new Attempt(host);
        var sourcePort = 0;
        var stage = ProbeStage.LocalProxy;
        TimeSpan? proxy = null, tls = null, headers = null;
        int? status = null;
        var received = 0;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        var token = deadline.Token;
        handler ??= new();
        handler.Proxy = LocalProxyGuard.LocalProxy(port);
        handler.UseProxy = true;
        handler.AllowAutoRedirect = false;
        handler.UseCookies = false;
        handler.ConnectCallback = async (context, cancellation) =>
        {
            if (context.DnsEndPoint.Host != Global.Loopback || context.DnsEndPoint.Port != port)
                throw new HttpRequestException("Expected local SOCKS endpoint");
            using var connect = CancellationTokenSource.CreateLinkedTokenSource(cancellation, token);
            connect.CancelAfter(TimeSpan.FromSeconds(1));
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(IPAddress.Loopback, port, connect.Token).ConfigureAwait(false);
                lock (attempt)
                {
                    // The handler may finish a connection after the request was cancelled.
                    if (sourcePort < 0) throw new OperationCanceledException(token);
                    if (sourcePort != 0) Active.TryRemove(new KeyValuePair<int, Attempt>(sourcePort, attempt));
                    proxy = clock.Elapsed;
                    stage = ProbeStage.Tunnel;
                    sourcePort = ((IPEndPoint)socket.LocalEndPoint!).Port;
                    Active[sourcePort] = attempt;
                }
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        };
        handler.PlaintextStreamFilter = (context, _) =>
        {
            // The SOCKS handshake and remote TLS negotiation are both complete.
            tls = clock.Elapsed;
            stage = ProbeStage.Headers;
            return ValueTask.FromResult(context.PlaintextStream);
        };

        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(SiteCheckManager.ProbeUserAgent);
        var timedOut = false;
        try
        {
            using var response = await client.GetAsync($"https://{host}{path}", HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            headers = clock.Elapsed;
            status = (int)response.StatusCode;
            if (status is < 200 or >= 400)
            {
                stage = ProbeStage.HttpError;
            }
            else
            {
                stage = ProbeStage.Body;
                await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                var buffer = new byte[8192];
                while (received < SiteCheckManager.ProbeBytes)
                {
                    var n = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, SiteCheckManager.ProbeBytes - received)), token)
                        .ConfigureAwait(false);
                    if (n == 0) break;
                    received += n;
                }
                stage = ProbeStage.Complete;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or IOException or OperationCanceledException)
        {
            timedOut = token.IsCancellationRequested || ex is OperationCanceledException || ex.InnerException is OperationCanceledException;
        }
        finally
        {
            lock (attempt)
            {
                if (sourcePort != 0) Active.TryRemove(new KeyValuePair<int, Attempt>(sourcePort, attempt));
                sourcePort = -1;
            }
        }
        ct.ThrowIfCancellationRequested();
        var exit = Volatile.Read(ref attempt.ExitNumber);
        return new(stage, clock.Elapsed, timedOut, proxy, tls, headers, status, received, exit == 0 ? null : exit);
    }
}
