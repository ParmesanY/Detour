using System.Net.NetworkInformation;

namespace ServiceLib.Common;

/// <summary>
/// Names of the TUN adapters Detour's cores create. Any program can list network adapters, and "singbox_tun" /
/// "xray_tun" say "VPN" outright; with <see cref="TunModeItem.NeutralName" /> on (off by default) the adapter gets an
/// ordinary Windows-style name instead. The neutral name must never look like a physical card ("Ethernet", "Wi-Fi"):
/// Detour finds the real network card by name, and mistaking the tunnel for it would bind winws and the direct DNS
/// to the tunnel. Its description ("sing-tun Tunnel") and type stay visible either way.
/// </summary>
public static class TunNames
{
    public const string SingboxDefault = "singbox_tun";
    public const string XrayDefault = "xray_tun";

    /// <summary>
    /// "Local Area Connection N" is how older Windows named adapters; Windows 10/11 say "Ethernet N", so a real
    /// card rarely has it. The first free one is taken.
    /// </summary>
    public static readonly IReadOnlyList<string> NeutralCandidates =
        [.. Enumerable.Range(7, 6).Select(n => $"Local Area Connection {n}")];

    // Words Detour's physical-card detection keys on (NetworkUtils): a tunnel name must contain none of them.
    private static readonly string[] _physicalWords = ["ethernet", "wlan", "wi-fi", "wifi", "airport"];

    public static bool LooksPhysical(string name) =>
        _physicalWords.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>First neutral name no other adapter on this PC has (<paramref name="taken"/>: existing names).</summary>
    public static string? FreeNeutral(IEnumerable<string> taken)
    {
        var set = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
        return NeutralCandidates.FirstOrDefault(n => !set.Contains(n));
    }

    public static string Singbox(Config? config) => Neutral(config) ?? SingboxDefault;

    public static string Xray(Config? config) => Neutral(config) ?? XrayDefault;

    /// <summary>Every name an adapter of ours may carry (the current one and the defaults of older runs).</summary>
    public static IReadOnlyList<string> AllOwn() => [SingboxDefault, XrayDefault, .. NeutralCandidates];

    // Retain the old cleanup attempt if Windows couldn't enumerate the installed devices.
    internal static Guid? InstalledId(string seed, string[]? installed)
    {
        var id = new Guid(MD5.HashData(Encoding.UTF8.GetBytes(seed)));
        return installed == null || installed.Contains(id.ToString("B"), StringComparer.OrdinalIgnoreCase) ? id : null;
    }

    /// <summary>The adapter is ours: one of our names with a TUN driver behind it (not a real card that happens to match).</summary>
    public static bool IsOwn(string name, string description) =>
        AllOwn().Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase))
        && (name.Contains("_tun", StringComparison.OrdinalIgnoreCase)
            || description.Contains("tun", StringComparison.OrdinalIgnoreCase));

    private static string? _neutral;

    private static string? Neutral(Config? config)
    {
        if (config?.TunModeItem?.NeutralName != true || !Utils.IsWindows())
        {
            return null;
        }
        if (_neutral != null)
        {
            return _neutral;
        }
        try
        {
            // Our own adapter of the last run may still exist under a candidate name: it isn't "taken".
            var taken = NetworkInterface.GetAllNetworkInterfaces()
                .Where(ni => !IsOwn(ni.Name, ni.Description))
                .Select(ni => ni.Name);
            _neutral = FreeNeutral(taken);
        }
        catch (Exception ex)
        {
            Logging.SaveLog("TunNames", ex);
        }
        return _neutral;
    }
}
