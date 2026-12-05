namespace ServiceLib.Models.Configs;

/// <summary>
/// Settings of the built-in zapret (Flowseal zapret-discord-youtube build) integration.
/// </summary>
public class ZapretItem
{
    /// <summary>Start winws together with the application.</summary>
    public bool Enabled { get; set; }

    /// <summary>Strategy file name from the release, e.g. "general.bat" or "general (ALT).bat".</summary>
    public string Strategy { get; set; } = ZapretStrategyParser.DefaultStrategy;

    /// <summary>Game filter mode, same values as Flowseal: disabled, all, tcp, udp.</summary>
    public string GameFilterMode { get; set; } = ZapretStrategyParser.GameFilterDisabled;

    /// <summary>Zapret 2 YouTube WS (wssize) mode: disabled, ws-disorder, ws-disorder2, ws-fake.</summary>
    public string YoutubeWsMode { get; set; } = ZapretStrategyParser.YoutubeWsDefault;

    /// <summary>macOS/Linux: local SOCKS port of tpws on 127.0.0.1. Windows: of ByeDPI while zapret is paused.</summary>
    public int SocksPort { get; set; } = ZapretManager.DefaultSocksPort;

    /// <summary>ByeDPI bypass arguments for the anti-cheat pause; empty = the author's default.</summary>
    public string? ByeDpiArgs { get; set; }

    /// <summary>Fragmentation strategy for the VPN connection itself (VpnStrategyManager), "" = off.</summary>
    public string VpnStrategy { get; set; } = string.Empty;

    /// <summary>Automatically skip winws/winws2 VPN desync when the active server already uses Xray finalmask fragmentation.</summary>
    public bool AutoDisableVpnOnFinalmask { get; set; } = true;

    /// <summary>Standalone Xray finalmask policy: "auto" (sanitize + keep), "override" (replace with preset), or "strip".</summary>
    public string FinalmaskMode { get; set; } = FinalmaskHelper.ModeAuto;

    /// <summary>Standalone Xray finalmask preset: "", "tls_mild", "tls_fine", "tls_tiny", or "wg_noise".</summary>
    public string FinalmaskPreset { get; set; } = FinalmaskHelper.PresetOff;

    /// <summary>
    /// Self-healing: when zapret→VPN rules are stuck on the VPN, pick a new strategy in the background
    /// and, if no strategy helps, install a newer Flowseal release (ZapretHealer).
    /// </summary>
    public bool AutoHeal { get; set; } = true;

    /// <summary>
    /// Desync args from the Detour Map registry, laid over the general profile of <see cref="Strategy" />
    /// (ZapretDesync). Null: the .bat as is.
    /// </summary>
    public string? Desync { get; set; }

    /// <summary>
    /// Windows: a record-split VPN strategy name ("records", "records tiny first"). When set, zapret rules' sites
    /// don't go through winws but through the core, which cuts their TLS ClientHello into several TLS records
    /// (winws can't). Picked by the strategy picker; empty = winws as usual.
    /// </summary>
    public string SiteRecords { get; set; } = string.Empty;

    /// <summary>Where <see cref="Desync" /> came from, for the UI ("registry: 4 of 4 people on AS12389").</summary>
    public string? DesyncNote { get; set; }

    /// <summary>Ask Detour Map which strategies work for this ISP and try those first when picking one.</summary>
    public bool RegistryHints { get; set; } = true;

    /// <summary>Installed release tag, empty if zapret is not installed.</summary>
    public string? InstalledVersion { get; set; }
}
