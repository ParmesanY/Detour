using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace ServiceLib.Handler;

/// <summary>One thing a program on this PC can see.</summary>
/// <param name="Level">Ok: nothing to see; Info: visible but harmless or unavoidable; Warn: worth fixing.</param>
public sealed record VisibilityFinding(VisibilityLevel Level, string Text, string? Fix = null);

public enum VisibilityLevel
{
    Ok,
    Info,
    Warn,
}

public enum Socks5Auth
{
    /// <summary>Accepts anyone: any program can use it and ask it where the server is.</summary>
    NoAuth,

    /// <summary>Wants a login and password.</summary>
    Password,

    /// <summary>Not a SOCKS5 proxy (an API port, closed while probing...).</summary>
    NotSocks,
}

/// <summary>
/// "What a Russian app sees on this PC": the signs local programs use to spot a VPN (since 2026 Russian
/// services must look for it; runetfreedom showed detection through an open local proxy). Only checks
/// what any unprivileged program can check: process list, network adapters, the route to the internet,
/// local proxy ports, and the time zone against the IP sites see. Reads and probes only, changes nothing.
/// </summary>
public static class VpnVisibilityReport
{
    // Process names (without .exe) that detection lists look for; ours and other clients'.
    private static readonly HashSet<string> _vpnProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "xray", "sing-box", "v2ray", "mihomo", "clash", "clash-meta", "verge-mihomo", "tor", "lyrebird",
        "snowflake-client", "winws2", "winws", "tpws", "goodbyedpi", "Detour", "v2rayN", "Throne", "ThroneCore",
        "nekoray", "nekobox", "Happ", "Hiddify", "HiddifyCli", "AmneziaVPN", "AmneziaWG", "amneziawg",
        "wireguard", "openvpn", "openvpn-gui", "warp-svc", "ProtonVPN", "tg-ws-proxy", "TgWsProxy",
    };

    private static readonly string[] _adapterMarks =
    [
        "tun", "wintun", "sing-tun", "wireguard", "amnezia", "tap-windows", "openvpn", "vpn", "warp", "tunnel",
    ];

    // Windows time zone ids and IANA ids of Russia.
    private static readonly HashSet<string> _russianZones = new(StringComparer.OrdinalIgnoreCase)
    {
        "Kaliningrad Standard Time", "Russian Standard Time", "Volgograd Standard Time", "Astrakhan Standard Time",
        "Saratov Standard Time", "Russia Time Zone 3", "Ekaterinburg Standard Time", "Omsk Standard Time",
        "N. Central Asia Standard Time", "Altai Standard Time", "Tomsk Standard Time", "North Asia Standard Time",
        "North Asia East Standard Time", "Yakutsk Standard Time", "Transbaikal Standard Time",
        "Vladivostok Standard Time", "Magadan Standard Time", "Sakhalin Standard Time", "Russia Time Zone 10",
        "Russia Time Zone 11",
        "Europe/Kaliningrad", "Europe/Moscow", "Europe/Simferopol", "Europe/Kirov", "Europe/Volgograd",
        "Europe/Astrakhan", "Europe/Saratov", "Europe/Ulyanovsk", "Europe/Samara", "Asia/Yekaterinburg",
        "Asia/Omsk", "Asia/Novosibirsk", "Asia/Barnaul", "Asia/Tomsk", "Asia/Novokuznetsk", "Asia/Krasnoyarsk",
        "Asia/Irkutsk", "Asia/Chita", "Asia/Yakutsk", "Asia/Khandyga", "Asia/Vladivostok", "Asia/Ust-Nera",
        "Asia/Magadan", "Asia/Sakhalin", "Asia/Srednekolymsk", "Asia/Kamchatka", "Asia/Anadyr",
    };

    // Russian services whose rule decides which IP they see.
    private static readonly string[] _russianServices = ["gosuslugi.ru", "online.sberbank.ru", "ozon.ru"];

    public static bool IsVpnProcess(string processName) =>
        _vpnProcesses.Contains(Path.GetFileNameWithoutExtension(processName));

    public static bool LooksLikeVpnAdapter(string name, string description)
    {
        var text = $"{name} {description}";
        return _adapterMarks.Any(m => text.Contains(m, StringComparison.OrdinalIgnoreCase))
               // "Teredo Tunneling" and the like are Windows' own IPv6 helpers, not VPNs.
               && !text.Contains("Teredo", StringComparison.OrdinalIgnoreCase)
               && !text.Contains("6to4", StringComparison.OrdinalIgnoreCase)
               && !text.Contains("ISATAP", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsRussianTimeZone(string timeZoneId) => _russianZones.Contains(timeZoneId);

    /// <summary>Server's answer to the SOCKS5 greeting "05 02 00 02" (we offer no-auth and password).</summary>
    public static Socks5Auth ParseSocksGreeting(ReadOnlySpan<byte> reply) =>
        reply.Length < 2 || reply[0] != 5
            ? Socks5Auth.NotSocks
            : reply[1] switch
            {
                0x00 => Socks5Auth.NoAuth,
                0x02 or 0xFF => Socks5Auth.Password,
                _ => Socks5Auth.NotSocks,
            };

    public static VisibilityFinding ProcessesFinding(IReadOnlyCollection<string> vpnProcesses) =>
        vpnProcesses.Count == 0
            ? new(VisibilityLevel.Ok, AppText.VisProcessesNone)
            : new(VisibilityLevel.Info, string.Format(AppText.VisProcesses, string.Join(", ", vpnProcesses)), AppText.VisProcessesFix);

    public static VisibilityFinding AdaptersFinding(IReadOnlyCollection<string> adapters, string? routeAdapter)
    {
        if (adapters.Count == 0)
        {
            return new(VisibilityLevel.Ok, AppText.VisAdaptersNone);
        }
        var text = string.Format(AppText.VisAdapters, string.Join(", ", adapters));
        if (routeAdapter != null)
        {
            text += " " + string.Format(AppText.VisRoute, routeAdapter);
        }
        return new(VisibilityLevel.Info, text, AppText.VisAdaptersFix);
    }

    public static VisibilityFinding ProxyFinding(int port, string owner, Socks5Auth auth, bool onAllInterfaces) => auth switch
    {
        Socks5Auth.NoAuth => new(VisibilityLevel.Warn,
            string.Format(onAllInterfaces ? AppText.VisProxyOpenLan : AppText.VisProxyOpen, port, owner), AppText.VisProxyOpenFix),
        Socks5Auth.Password => new(VisibilityLevel.Ok, string.Format(AppText.VisProxyLocked, port, owner)),
        _ => new(VisibilityLevel.Info, string.Format(AppText.VisPortOther, port, owner)),
    };

    /// <param name="mode">The rule for a Russian service; null when no rule covers it.</param>
    public static VisibilityFinding RussianServicesFinding(string host, EConnectionMode? mode) =>
        mode is EConnectionMode.Direct or EConnectionMode.Zapret
            ? new(VisibilityLevel.Ok, string.Format(AppText.VisRuDirect, host))
            : new(VisibilityLevel.Warn, string.Format(AppText.VisRuVpn, host), AppText.VisRuVpnFix);

    /// <returns>null when the exit country is unknown.</returns>
    public static VisibilityFinding? TimeZoneFinding(string timeZoneId, string timeZoneName, string? exitCountryCode, string? exitCountry)
    {
        if (exitCountryCode.IsNullOrEmpty())
        {
            return null;
        }
        var ruZone = IsRussianTimeZone(timeZoneId);
        var ruExit = exitCountryCode.Equals("RU", StringComparison.OrdinalIgnoreCase);
        return ruZone && !ruExit
            ? new(VisibilityLevel.Info, string.Format(AppText.VisTimeZoneMismatch, timeZoneName, exitCountry ?? exitCountryCode), AppText.VisTimeZoneFix)
            : new(VisibilityLevel.Ok, string.Format(AppText.VisTimeZoneOk, timeZoneName, exitCountry ?? exitCountryCode));
    }

    public static string Format(IEnumerable<VisibilityFinding> findings, DateTime now)
    {
        var list = findings.ToList();
        var sb = new StringBuilder();
        sb.AppendLine($"=== {AppText.VisTitle} {now:yyyy-MM-dd HH:mm} ===");
        sb.AppendLine(AppText.VisIntro);
        sb.AppendLine();
        foreach (var f in list)
        {
            var mark = f.Level switch
            {
                VisibilityLevel.Warn => "[!] ",
                VisibilityLevel.Info => "[i] ",
                _ => "[ok]",
            };
            sb.AppendLine($"{mark} {f.Text}");
            if (f.Fix.IsNotEmpty())
            {
                sb.AppendLine($"     → {f.Fix}");
            }
        }
        sb.AppendLine();
        var warn = list.Count(f => f.Level == VisibilityLevel.Warn);
        sb.AppendLine(warn == 0 ? AppText.VisSummaryOk : string.Format(AppText.VisSummaryWarn, warn));
        return sb.ToString();
    }

    public static async Task<string> BuildAsync(Config config, CancellationToken ct = default)
    {
        var findings = new List<VisibilityFinding>();

        // 1. Processes: Process.GetProcesses() needs no rights.
        var processes = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var vpnPids = new Dictionary<int, string>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (IsVpnProcess(p.ProcessName))
                {
                    processes.Add(p.ProcessName + ".exe");
                    vpnPids[p.Id] = p.ProcessName + ".exe";
                }
            }
        }
        findings.Add(ProcessesFinding(processes));

        // 2. Adapters and the route to the internet.
        var adapters = new List<string>();
        string? routeAdapter = null;
        try
        {
            var bestIndex = BestInterfaceIndex(IPAddress.Parse("8.8.8.8"));
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || !LooksLikeVpnAdapter(ni.Name, ni.Description))
                {
                    continue;
                }
                adapters.Add($"«{ni.Name}» ({ni.Description})");
                if (bestIndex is { } idx && ni.Supports(NetworkInterfaceComponent.IPv4)
                    && ni.GetIPProperties().GetIPv4Properties()?.Index == idx)
                {
                    routeAdapter = ni.Name;
                }
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog("VpnVisibility", ex);
        }
        findings.Add(AdaptersFinding(adapters, routeAdapter));

        // 3. Local ports of VPN processes: what a port scan finds.
        foreach (var (address, port, pid) in PortOwner.Listeners()
                     .Where(l => vpnPids.ContainsKey(l.Pid))
                     .DistinctBy(l => l.Port)
                     .OrderBy(l => l.Port))
        {
            ct.ThrowIfCancellationRequested();
            var anyIf = address.Equals(IPAddress.Any);
            var target = anyIf || IPAddress.IsLoopback(address) ? IPAddress.Loopback : address;
            var auth = await ProbeSocksAsync(target, port, ct);
            findings.Add(ProxyFinding(port, vpnPids[pid], auth, anyIf));
        }

        // 4. Which IP Russian services see: decided by the rules.
        foreach (var host in _russianServices)
        {
            findings.Add(RussianServicesFinding(host, SiteCheckManager.FindRule(config.ConnectionRules, host)?.Mode));
        }

        // 5. Time zone against the IP ordinary apps go out with.
        var (code, country) = await ExitCountryAsync(ct);
        var tz = TimeZoneInfo.Local;
        if (TimeZoneFinding(tz.Id, tz.DisplayName, code, country) is { } tzFinding)
        {
            findings.Add(tzFinding);
        }
        else
        {
            findings.Add(new(VisibilityLevel.Info, AppText.VisExitUnknown));
        }

        return Format(findings, DateTime.Now);
    }

    private static async Task<Socks5Auth> ProbeSocksAsync(IPAddress address, int port, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(3));
            using var client = new TcpClient();
            await client.ConnectAsync(address, port, cts.Token);
            var stream = client.GetStream();
            await stream.WriteAsync(new byte[] { 5, 2, 0, 2 }, cts.Token);
            var reply = new byte[2];
            var read = 0;
            while (read < 2)
            {
                var n = await stream.ReadAsync(reply.AsMemory(read), cts.Token);
                if (n == 0)
                {
                    break;
                }
                read += n;
            }
            return ParseSocksGreeting(reply.AsSpan(0, read));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Socks5Auth.NotSocks;
        }
        catch (SocketException)
        {
            return Socks5Auth.NotSocks;
        }
        catch (IOException)
        {
            return Socks5Auth.NotSocks;
        }
    }

    private static async Task<(string? Code, string? Country)> ExitCountryAsync(CancellationToken ct)
    {
        try
        {
            // The way ordinary apps go: TUN, or the system proxy.
            using var handler = new HttpClientHandler { UseProxy = true, Proxy = WebRequest.GetSystemWebProxy() };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            var json = JsonUtils.ParseJson(await client.GetStringAsync("https://ipwho.is/", ct));
            return (json?["country_code"]?.ToString(), json?["country"]?.ToString());
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Logging.SaveLog("VpnVisibility", ex);
            return (null, null);
        }
    }

    [DllImport("iphlpapi.dll")]
    private static extern int GetBestInterface(uint destAddr, out uint bestIfIndex);

    private static int? BestInterfaceIndex(IPAddress destination)
    {
        if (!Utils.IsWindows())
        {
            return null;
        }
        var addr = BitConverter.ToUInt32(destination.GetAddressBytes(), 0);
        return GetBestInterface(addr, out var index) == 0 && index <= int.MaxValue ? (int)index : null;
    }
}
