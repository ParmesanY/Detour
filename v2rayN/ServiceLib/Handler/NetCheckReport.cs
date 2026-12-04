using System.Net.Security;
using System.Security.Authentication;

namespace ServiceLib.Handler;

/// <summary>
/// "Check the network": what the ISP blocks and how, in a text report with advice. Every connection is bound
/// to the physical network card and names are resolved over DoH, so the VPN tunnel doesn't hide the ISP.
/// zapret, if running, still acts on its listed sites: the report says so.
/// </summary>
public static class NetCheckReport
{
    /// <summary>Cloudflare's MASQUE entry for HTTP/2 over TCP (usque's default endpoint_h2_v4).</summary>
    private const string MasqueH2Entry = "162.159.198.2";

    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(7);
    private static readonly TimeSpan _packetRoundTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan _packetTotalTimeout = TimeSpan.FromSeconds(15);
    private const int _maxBytes = 64 * 1024;
    private const int Mss = 1400;
    private const int MaxPacketRounds = 18;
    private const int TargetPackets = 40;
    public const int ClearPacketThreshold = 30;
    public const long ByteFreezeBoundary = 13_000;

    public sealed record HttpsResult(bool Tcp, bool Tls, int Bytes, long Ms, string Status, string Error, bool DpiLike);

    public enum FreezeKind
    {
        Unknown,
        ByBytes,
        ByPackets,
    }

    /// <summary>
    /// Result of sending tiny HTTP/1.1 keep-alive HEAD requests over one TLS connection: separates a ~25-packet
    /// TSPU freeze (stalls after a few KB and ~20–30 packets) from a 16 KB volume freeze (small packets keep passing).
    /// </summary>
    public sealed record PacketProbeResult(
        bool Tcp,
        bool Tls,
        int Rounds,
        int EstimatedPackets,
        long BytesSent,
        long BytesReceived,
        bool Stalled,
        bool ServerClosed,
        string Error);

    private static readonly (string Name, string Host, string Path)[] _sites =
    [
        ("Яндекс (контроль)", "ya.ru", "/"),
        ("Cloudflare", "speed.cloudflare.com", "/__down?bytes=65536"),
        ("Hetzner", "nbg1-speed.hetzner.com", "/100MB.bin"),
        ("OVH", "proof.ovh.net", "/files/1Mb.dat"),
        ("Vultr", "fra-de-ping.vultr.com", "/vultr.com.100MB.bin"),
        ("Linode/Akamai", "speedtest.frankfurt.linode.com", "/100MB-frankfurt.bin"),
        ("Google", "www.google.com", "/"),
        ("YouTube", "www.youtube.com", "/"),
        ("Discord", "discord.com", "/"),
        ("Telegram", "telegram.org", "/"),
        ("Instagram", "www.instagram.com", "/"),
        ("X (Twitter)", "x.com", "/"),
        ("Rutracker", "rutracker.org", "/forum/index.php"),
        ("ChatGPT", "chatgpt.com", "/"),
        ("GitHub", "github.com", "/"),
    ];

    private static readonly string[] _hosting = ["Cloudflare", "Hetzner", "OVH", "Vultr", "Linode/Akamai"];

    public static async Task<string> BuildAsync(Config config, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        var local = ZapretWatchdog.PhysicalIPv4Address();
        sb.AppendLine($"=== {AppText.NetCheckTitle} {DateTime.Now:yyyy-MM-dd HH:mm} ===");
        sb.AppendLine(local == null ? AppText.NetCheckNoNic : AppText.NetCheckViaNic);
        if (ZapretManager.Instance.IsRunning)
        {
            sb.AppendLine(AppText.NetCheckZapretOn);
        }
        sb.AppendLine();

        // 1. Sites and hosting: ISP DNS vs DoH, then a 64 KB download over the real address.
        sb.AppendLine(AppText.NetCheckSites);
        var dnsStubs = 0;
        var byteFrozenHosting = new List<string>();
        var packetFrozenHosting = new List<(string Name, int Packets)>();
        var deadHosting = new List<string>();
        var blockedSites = new List<string>();
        var realIps = new Dictionary<string, IPAddress>();
        foreach (var (name, host, path) in _sites)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(name);
            var system = await ResolveSystemAsync(host, ct);
            var doh = await ZapretWatchdog.ResolveDirectAsync(host, local, ct);
            string dns;
            if (system.Length == 0)
            {
                dns = AppText.NetCheckDnsNone;
            }
            else if (system.Any(IsBogon))
            {
                dns = string.Format(AppText.NetCheckDnsStub, system[0]);
                dnsStubs++;
            }
            else
            {
                dns = AppText.NetCheckDnsOk;
            }
            var ip = doh.FirstOrDefault() ?? system.FirstOrDefault(a => !IsBogon(a));
            string line;
            PacketProbeResult? packetProbe = null;
            if (ip == null)
            {
                line = AppText.NetCheckNoIp;
            }
            else
            {
                realIps[host] = ip;
                var r = await HttpsAsync(ip, host, host, path, local, ct);
                line = Format(r);
                if (_hosting.Contains(name) && r.Tls && r.Error.Length > 0 && r.Bytes is > 0 and < 40_000)
                {
                    // Distinguish a ~25-packet freeze (stalls on tiny keep-alive packets well under 16 KB) from a
                    // classic 16 KB volume freeze (small packets keep passing beyond 30+ packets).
                    progress?.Report(string.Format(AppText.NetCheckPacketsProgress, name));
                    packetProbe = await ProbePacketsAsync(ip, host, host, path, local, ct);
                    if (ClassifyFreeze(packetProbe) == FreezeKind.ByPackets)
                    {
                        packetFrozenHosting.Add((name, packetProbe.EstimatedPackets));
                    }
                    else
                    {
                        byteFrozenHosting.Add(name);
                    }
                }
                // A hosting network cut before any data (TLS silence/reset, or no TCP at all): a VPN server there
                // doesn't work from here whatever its protocol.
                else if (_hosting.Contains(name) && (r.DpiLike || !r.Tcp))
                {
                    deadHosting.Add(name);
                }
                if (!_hosting.Contains(name) && (r.DpiLike || !r.Tcp))
                {
                    blockedSites.Add(name);
                }
            }
            sb.AppendLine($"{name,-20} {dns}; {line}");
            if (packetProbe != null)
            {
                sb.AppendLine(FormatPackets(packetProbe));
            }
        }
        sb.AppendLine();

        // 2. SNI filter: one foreign server, a blocked name vs its own name. A server refusing an unknown
        // name answers with a TLS alert; DPI resets the connection or goes silent.
        sb.AppendLine(AppText.NetCheckSni);
        var sniDpi = false;
        if (realIps.TryGetValue("speed.cloudflare.com", out var cfIp))
        {
            foreach (var (label, sni) in new[] { (AppText.NetCheckSniOwn, "speed.cloudflare.com"), ("rutracker.org", "rutracker.org"), ("discord.com", "discord.com") })
            {
                progress?.Report("SNI " + sni);
                var r = await HttpsAsync(cfIp, sni, "speed.cloudflare.com", "/__down?bytes=65536", local, ct);
                sniDpi |= r.DpiLike && sni != "speed.cloudflare.com";
                sb.AppendLine($"Cloudflare, SNI {label,-22} {Format(r)}");
            }
        }
        sb.AppendLine();

        // 3. Plain TCP to addresses that are often blocked by IP.
        sb.AppendLine(AppText.NetCheckIps);
        var ipBlocked = new List<string>();
        foreach (var (name, addr, port) in new[]
                 {
                     ("Telegram DC2", "149.154.167.51", 443), ("Telegram DC4", "149.154.167.91", 443),
                     ("Cloudflare WARP", "162.159.192.1", 2408), ("Cloudflare 1.1.1.1", "1.1.1.1", 443),
                 })
        {
            progress?.Report(name);
            var ok = await TcpAsync(IPAddress.Parse(addr), port, local, ct);
            if (!ok)
            {
                ipBlocked.Add(name);
            }
            sb.AppendLine($"{name,-20} {addr}:{port}  {(ok ? AppText.NetCheckOk : AppText.NetCheckNoAnswer)}");
        }
        // The default WARP entry is closed: look for one of the others the WARP page offers.
        string? warpOpen = null;
        if (ipBlocked.Contains("Cloudflare WARP"))
        {
            foreach (var ep in WarpManager.Endpoints.Where(e => e != WarpManager.DefaultEndpoint))
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report("WARP " + ep);
                var i = ep.LastIndexOf(':');
                if (IPAddress.TryParse(ep[..i].Trim('[', ']'), out var a) && int.TryParse(ep[(i + 1)..], out var p)
                    && await TcpAsync(a, p, local, ct))
                {
                    warpOpen = ep;
                    break;
                }
            }
            sb.AppendLine(warpOpen != null ? string.Format(AppText.NetCheckWarpAlt, warpOpen) : AppText.NetCheckWarpNone);
        }
        // WireGuard WARP closed: MASQUE's HTTP/2 entry (TCP 443) is what usque would use instead.
        var masqueOpen = false;
        if (ipBlocked.Contains("Cloudflare WARP") && warpOpen == null)
        {
            progress?.Report("WARP MASQUE");
            masqueOpen = await TcpAsync(IPAddress.Parse(MasqueH2Entry), 443, local, ct);
            sb.AppendLine(string.Format(masqueOpen ? AppText.NetCheckMasqueOpen : AppText.NetCheckMasqueClosed, MasqueH2Entry));
        }
        sb.AppendLine();

        // Advice from what was found.
        sb.AppendLine(AppText.NetCheckAdvice);
        var advice = BuildAdvice(dnsStubs, byteFrozenHosting, packetFrozenHosting, deadHosting, warpOpen, masqueOpen, sniDpi, blockedSites, ipBlocked);
        foreach (var a in advice)
        {
            sb.AppendLine("• " + a);
        }
        return sb.ToString();
    }

    public static List<string> BuildAdvice(
        int dnsStubs,
        IReadOnlyList<string> byteFrozenHosting,
        IReadOnlyList<(string Name, int Packets)> packetFrozenHosting,
        IReadOnlyList<string> deadHosting,
        string? warpOpen,
        bool masqueOpen,
        bool sniDpi,
        IReadOnlyList<string> blockedSites,
        IReadOnlyList<string> ipBlocked)
    {
        var advice = new List<string>();
        if (dnsStubs > 0)
        {
            advice.Add(AppText.NetCheckAdviceDns);
        }
        if (packetFrozenHosting.Count > 0)
        {
            var avgPackets = (int)Math.Round(packetFrozenHosting.Average(x => x.Packets));
            advice.Add(string.Format(AppText.NetCheckAdvicePacketFreeze, string.Join(", ", packetFrozenHosting.Select(x => x.Name)), avgPackets));
        }
        if (byteFrozenHosting.Count > 0)
        {
            advice.Add(string.Format(AppText.NetCheckAdviceFreeze, string.Join(", ", byteFrozenHosting)));
        }
        if (deadHosting.Count > 0)
        {
            advice.Add(string.Format(AppText.NetCheckAdviceHostingDead, string.Join(", ", deadHosting)));
        }
        if (warpOpen != null)
        {
            advice.Add(string.Format(AppText.NetCheckAdviceWarp, warpOpen));
        }
        if (masqueOpen)
        {
            advice.Add(AppText.NetCheckAdviceMasque);
        }
        if (sniDpi || blockedSites.Count > 0)
        {
            advice.Add(string.Format(AppText.NetCheckAdviceSni, string.Join(", ", blockedSites.DefaultIfEmpty("—"))));
        }
        if (ipBlocked.Count > 0)
        {
            var warpClosed = ipBlocked.Contains("Cloudflare WARP") && warpOpen == null && !masqueOpen;
            advice.Add(string.Format(warpClosed ? AppText.NetCheckAdviceIpNoWarp : AppText.NetCheckAdviceIp, string.Join(", ", ipBlocked)));
        }
        if (advice.Count == 0)
        {
            advice.Add(AppText.NetCheckAdviceNone);
        }
        return advice;
    }

    public static FreezeKind ClassifyFreeze(PacketProbeResult r)
    {
        if (!r.Tcp || !r.Tls)
        {
            return FreezeKind.Unknown;
        }
        if (r.Stalled)
        {
            return r.BytesReceived < ByteFreezeBoundary ? FreezeKind.ByPackets : FreezeKind.ByBytes;
        }
        return r.EstimatedPackets >= ClearPacketThreshold ? FreezeKind.ByBytes : FreezeKind.Unknown;
    }

    public static string FormatPackets(PacketProbeResult r)
    {
        var totalKb = Math.Round((r.BytesSent + r.BytesReceived) / 1024.0, 1);
        var recvKb = Math.Round(r.BytesReceived / 1024.0, 1);
        return ClassifyFreeze(r) switch
        {
            FreezeKind.ByPackets => string.Format(AppText.NetCheckPacketsFreeze, r.EstimatedPackets, totalKb),
            FreezeKind.ByBytes when !r.Stalled => string.Format(AppText.NetCheckPacketsPassed, r.EstimatedPackets, totalKb),
            FreezeKind.ByBytes => string.Format(AppText.NetCheckPacketsBytes, r.EstimatedPackets, recvKb),
            _ when r.ServerClosed => string.Format(AppText.NetCheckPacketsClosed, r.EstimatedPackets),
            _ => string.Format(AppText.NetCheckPacketsFail, r.Error.IsNotEmpty() ? r.Error : AppText.NetCheckTimeout),
        };
    }

    public static string Format(HttpsResult r)
    {
        if (!r.Tcp)
        {
            return string.Format(AppText.NetCheckIpDead, r.Error);
        }
        if (!r.Tls)
        {
            return string.Format(AppText.NetCheckTlsFail, r.Error);
        }
        var kb = Math.Round(r.Bytes / 1024.0, 1);
        if (r.Error.Length > 0)
        {
            return r.Bytes is > 0 and < 40_000
                ? string.Format(AppText.NetCheckFreeze, kb, r.Ms)
                : string.Format(AppText.NetCheckCut, kb, r.Error);
        }
        return r.Bytes == 0 ? AppText.NetCheckNoReply : string.Format(AppText.NetCheckWorks, kb, r.Ms, r.Status);
    }

    /// <summary>Private, loopback, CGNAT and benchmark ranges: what ISP DNS stubs return.</summary>
    public static bool IsBogon(IPAddress a)
    {
        if (a.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }
        var b = a.GetAddressBytes();
        return b[0] is 0 or 10 or 127
               || (b[0] == 169 && b[1] == 254)
               || (b[0] == 172 && b[1] is >= 16 and <= 31)
               || (b[0] == 192 && b[1] == 168)
               || (b[0] == 100 && b[1] is >= 64 and <= 127)
               || (b[0] == 198 && b[1] is 18 or 19);
    }

    private static async Task<IPAddress[]> ResolveSystemAsync(string host, CancellationToken ct)
    {
        try
        {
            return (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, ct)).ToArray();
        }
        catch (SocketException)
        {
            return [];
        }
    }

    private static async Task<bool> TcpAsync(IPAddress ip, int port, IPAddress? local, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await using var s = await ZapretWatchdog.ConnectBoundAsync([ip], port, local, cts.Token);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return false;
        }
    }

    /// <summary>TCP, TLS with the given SNI, GET with the given Host, read up to 64 KB.</summary>
    public static async Task<HttpsResult> HttpsAsync(IPAddress ip, string sni, string host, string path, IPAddress? local, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_timeout);
        Stream stream;
        try
        {
            stream = await ZapretWatchdog.ConnectBoundAsync([ip], 443, local, cts.Token);
        }
        catch (Exception ex) when (ex is SocketException or IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return new(false, false, 0, sw.ElapsedMilliseconds, "", ex is OperationCanceledException ? AppText.NetCheckTimeout : ex.Message, false);
        }

        await using var _ = stream;
        await using var ssl = new SslStream(stream, false, (_, _, _, _) => true);
        try
        {
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = sni,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            }, cts.Token);
        }
        catch (Exception ex) when (ex is AuthenticationException or IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            var (text, dpi) = ClassifyTlsError(ex);
            return new(true, false, 0, sw.ElapsedMilliseconds, "", text, dpi);
        }

        var bytes = 0;
        var status = "";
        try
        {
            var request = Encoding.ASCII.GetBytes($"GET {path} HTTP/1.1\r\nHost: {host}\r\nUser-Agent: Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/142.0\r\nAccept: */*\r\nConnection: close\r\n\r\n");
            await ssl.WriteAsync(request, cts.Token);
            var buffer = new byte[16384];
            while (bytes < _maxBytes)
            {
                var n = await ssl.ReadAsync(buffer, cts.Token);
                if (n == 0)
                {
                    break;
                }
                if (bytes == 0)
                {
                    status = Encoding.ASCII.GetString(buffer, 0, Math.Min(n, 15)).Trim();
                }
                bytes += n;
            }
            return new(true, true, bytes, sw.ElapsedMilliseconds, status, "", false);
        }
        catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return new(true, true, bytes, sw.ElapsedMilliseconds, status, AppText.NetCheckStalled, bytes is > 0 and < 40_000);
        }
    }

    /// <summary>
    /// Sends a series of tiny HTTP/1.1 keep-alive HEAD requests over one TLS connection bound to the physical NIC.
    /// Each round-trip adds ≥2 TCP packets for only a few hundred bytes, so a ~25-packet TSPU freeze triggers long
    /// before 16 KB of data arrive, whereas a pure 16 KB byte freeze lets all small packets pass.
    /// </summary>
    public static async Task<PacketProbeResult> ProbePacketsAsync(
        IPAddress ip,
        string sni,
        string host,
        string path,
        IPAddress? local,
        CancellationToken ct,
        int port = 443,
        TimeSpan? roundTimeout = null)
    {
        var perRound = roundTimeout ?? _packetRoundTimeout;
        using var totalCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        totalCts.CancelAfter(_packetTotalTimeout);
        Stream rawStream;
        try
        {
            rawStream = await ZapretWatchdog.ConnectBoundAsync([ip], port, local, totalCts.Token);
        }
        catch (Exception ex) when (ex is SocketException or IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return new(false, false, 0, 0, 0, 0, false, false, ex is OperationCanceledException ? AppText.NetCheckTimeout : ex.Message);
        }

        await using var counting = new CountingStream(rawStream);
        await using var ssl = new SslStream(counting, false, (_, _, _, _) => true);
        try
        {
            using var hsCts = CancellationTokenSource.CreateLinkedTokenSource(totalCts.Token);
            hsCts.CancelAfter(_timeout);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = sni,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            }, hsCts.Token);
        }
        catch (Exception ex) when (ex is AuthenticationException or IOException or SocketException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            var (text, dpi) = ClassifyTlsError(ex);
            var hsPackets = 3 + Math.Max(1, Segments(counting.BytesSent)) + Segments(counting.BytesReceived);
            return new(true, false, 0, hsPackets, counting.BytesSent, counting.BytesReceived, dpi, false, text);
        }

        // TCP 3-way handshake (3) + ClientHello + Client Finished + server handshake segments.
        var packets = 3 + Math.Max(1, Segments(counting.BytesSent)) + 1 + Math.Max(1, Segments(counting.BytesReceived));
        var request = Encoding.ASCII.GetBytes(
            $"HEAD {path} HTTP/1.1\r\nHost: {host}\r\nUser-Agent: Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/142.0\r\nAccept: */*\r\nConnection: keep-alive\r\n\r\n");

        var rounds = 0;
        var serverClosed = false;
        for (var i = 0; i < MaxPacketRounds && packets < TargetPackets; i++)
        {
            // Already cleared the ~25-packet mark and approaching the 16 KB byte-freeze boundary: stop cleanly so
            // a pure 16 KB freeze isn't misread as a packet-count freeze.
            if (rounds > 0 && counting.BytesReceived >= ByteFreezeBoundary && packets >= ClearPacketThreshold)
            {
                break;
            }

            var sentBefore = counting.BytesSent;
            var recvBefore = counting.BytesReceived;
            try
            {
                using var roundCts = CancellationTokenSource.CreateLinkedTokenSource(totalCts.Token);
                roundCts.CancelAfter(perRound);

                await ssl.WriteAsync(request, roundCts.Token);
                await ssl.FlushAsync(roundCts.Token);
                packets += Math.Max(1, Segments(counting.BytesSent - sentBefore));

                var (eof, close) = await ReadHttpHeadersAsync(ssl, roundCts.Token);
                if (eof)
                {
                    packets += Segments(counting.BytesReceived - recvBefore);
                    serverClosed = true;
                    break;
                }

                packets += Math.Max(1, Segments(counting.BytesReceived - recvBefore));
                rounds++;
                if (close)
                {
                    serverClosed = true;
                    break;
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                packets += Segments(counting.BytesReceived - recvBefore);
                return new(true, true, rounds, packets, counting.BytesSent, counting.BytesReceived, true, false, AppText.NetCheckStalled);
            }
        }

        return new(true, true, rounds, packets, counting.BytesSent, counting.BytesReceived, false, serverClosed, "");
    }

    private static int Segments(long bytes) => bytes <= 0 ? 0 : (int)((bytes + Mss - 1) / Mss);

    /// <summary>Reads one HTTP response header block (terminated by CRLFCRLF) for a HEAD request.</summary>
    private static async Task<(bool Eof, bool CloseRequested)> ReadHttpHeadersAsync(Stream stream, CancellationToken ct)
    {
        var buf = new byte[8192];
        var filled = 0;
        while (filled < buf.Length)
        {
            var n = await stream.ReadAsync(buf.AsMemory(filled, buf.Length - filled), ct);
            if (n == 0)
            {
                return (true, true);
            }
            filled += n;
            var end = FindHeaderEnd(buf.AsSpan(0, filled));
            if (end >= 0)
            {
                var headers = Encoding.ASCII.GetString(buf, 0, end);
                return (false, ServerClosesConnection(headers));
            }
        }
        return (true, true);
    }

    private static int FindHeaderEnd(ReadOnlySpan<byte> data)
    {
        for (var i = 0; i <= data.Length - 4; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
            {
                return i;
            }
        }
        return -1;
    }

    public static bool ServerClosesConnection(string headers)
    {
        var lines = headers.Split("\r\n");
        if (lines.Length == 0)
        {
            return true;
        }
        var isHttp10 = lines[0].StartsWith("HTTP/1.0", StringComparison.OrdinalIgnoreCase);
        var sawKeepAlive = false;
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }
            if (!lines[i].AsSpan(0, colon).Trim().Equals("Connection", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            foreach (var token in lines[i][(colon + 1)..].Split(','))
            {
                var t = token.Trim();
                if (t.Equals("close", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                if (t.Equals("keep-alive", StringComparison.OrdinalIgnoreCase))
                {
                    sawKeepAlive = true;
                }
            }
        }
        return isHttp10 && !sawKeepAlive;
    }

    /// <summary>A TLS alert means the server itself refused; a reset or silence is what DPI does.</summary>
    private static (string Text, bool DpiLike) ClassifyTlsError(Exception ex)
    {
        if (ex is OperationCanceledException)
        {
            return (AppText.NetCheckTlsSilence, true);
        }
        var inner = ex;
        while (inner.InnerException != null)
        {
            inner = inner.InnerException;
        }
        return inner is SocketException { SocketErrorCode: SocketError.ConnectionReset }
            ? (AppText.NetCheckTlsReset, true)
            : ex is AuthenticationException
                ? (AppText.NetCheckTlsAlert, false)
                : (inner.Message, false);
    }

    /// <summary>Counts encrypted wire bytes passing beneath SslStream without altering framing.</summary>
    private sealed class CountingStream(Stream inner) : Stream
    {
        public long BytesSent { get; private set; }
        public long BytesReceived { get; private set; }

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = inner.Read(buffer, offset, count);
            if (n > 0) BytesReceived += n;
            return n;
        }

        public override int Read(Span<byte> buffer)
        {
            var n = inner.Read(buffer);
            if (n > 0) BytesReceived += n;
            return n;
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            var n = await inner.ReadAsync(buffer, offset, count, ct);
            if (n > 0) BytesReceived += n;
            return n;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            var n = await inner.ReadAsync(buffer, ct);
            if (n > 0) BytesReceived += n;
            return n;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            inner.Write(buffer, offset, count);
            BytesSent += count;
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            inner.Write(buffer);
            BytesSent += buffer.Length;
        }

        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            await inner.WriteAsync(buffer, offset, count, ct);
            BytesSent += count;
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            await inner.WriteAsync(buffer, ct);
            BytesSent += buffer.Length;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
