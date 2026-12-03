namespace ServiceLib.Handler;

/// <summary>
/// "Connect through a server": a ready-made two-hop chain, e.g. a Proton VPN WireGuard config through the
/// user's own VLESS server. The ISP sees only the entry server (WireGuard itself is blocked in Russia);
/// the exit's service sees only the entry's IP, and the entry server sees only encrypted WireGuard.
/// Built on the upstream proxy chain (ChildItems in data-flow order: entry first, exit last), which both
/// cores turn into the exit dialing through the entry (Xray sockopt.dialerProxy, sing-box detour).
/// </summary>
public static class ServerChain
{
    /// <summary>Profile kinds that can't carry the exit: no UDP for WireGuard (HTTP, Naive), or not a single server.</summary>
    public static readonly EConfigType[] NotEntry =
    [
        EConfigType.Custom, EConfigType.HTTP, EConfigType.Naive, EConfigType.ProxyChain, EConfigType.PolicyGroup,
    ];

    /// <summary>Why <paramref name="exit"/> can't be the last hop of a chain; null when it can.</summary>
    public static string? WhyNotExit(ProfileItem exit)
    {
        if (exit.ConfigType is EConfigType.Custom)
        {
            return AppText.ChainNoCustom;
        }
        if (exit.ConfigType.IsGroupType())
        {
            return AppText.ChainNoGroup;
        }
        // AmneziaWG needs the sing-box fork, which a chain doesn't start.
        if (AmneziaCore.IsAmnezia(exit))
        {
            return AppText.ChainNoAmnezia;
        }
        return null;
    }

    /// <summary>Why <paramref name="entry"/> can't carry <paramref name="exit"/>; null when it can.</summary>
    public static string? WhyNotEntry(ProfileItem entry, ProfileItem exit)
    {
        if (entry.IndexId == exit.IndexId)
        {
            return AppText.ChainSameServer;
        }
        if (NotEntry.Contains(entry.ConfigType))
        {
            return string.Format(AppText.ChainBadEntry, entry.Remarks);
        }
        return null;
    }

    /// <summary>The chain profile (not saved): "Proton NL#1 via My server", entry → exit.</summary>
    public static ProfileItem Create(ProfileItem entry, ProfileItem exit, string? subid)
    {
        var chain = new ProfileItem
        {
            ConfigType = EConfigType.ProxyChain,
            CoreType = ECoreType.Xray,
            Remarks = string.Format(AppText.ChainRemarks, exit.Remarks, entry.Remarks),
            Subid = subid ?? string.Empty,
        };
        chain.SetProtocolExtra(chain.GetProtocolExtra() with
        {
            GroupType = nameof(EConfigType.ProxyChain),
            ChildItems = Utils.List2String([entry.IndexId, exit.IndexId]),
        });
        return chain;
    }

    /// <summary>Saves the chain; returns its profile, or null with <paramref name="error"/> set.</summary>
    public static async Task<(ProfileItem? Chain, string? Error)> AddAsync(Config config, ProfileItem entry, ProfileItem exit, string? subid)
    {
        if ((WhyNotExit(exit) ?? WhyNotEntry(entry, exit)) is { } why)
        {
            return (null, why);
        }
        var chain = Create(entry, exit, subid);
        return await ConfigHandler.AddServerCommon(config, chain) == 0
            ? (chain, null)
            : (null, ResUI.OperationFailed);
    }
}
