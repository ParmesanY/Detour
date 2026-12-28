namespace ServiceLib.Manager;

/// <summary>Admission check for background probes only. Never infer permission from a failed connection.</summary>
public static class SiteAutoFixPolicy
{
    private static readonly System.Net.IPNetwork[] FakeNetworks = Global.FakeIPRanges.Concat(Global.FakeIPv6Ranges)
        .Select(range => System.Net.IPNetwork.Parse(range)).ToArray();

    public static bool CanProbe(Config config, string host, IReadOnlyList<MetadataItem> failures,
        IReadOnlyList<IPAddress>? resolved = null)
    {
        if (config.AutoFixSites == false || config.ConnectionRulesOverride != null
            || config.EmergencyItem?.Active == true || failures.Count == 0)
        {
            return false;
        }

        foreach (var rule in config.ConnectionRules ?? [])
        {
            if (!rule.Enabled)
            {
                continue;
            }
            // Use the compiler's expansion, including learned domains/IPs and preset processes.
            var (domains, ips, processes) = ConnectionRuleCompiler.Expand(rule, []);
            var restricted = rule.Mode is EConnectionMode.Block or EConnectionMode.Vpn or EConnectionMode.Warp;
            if (domains.Any(d => MatchesDomain(d, host) ?? restricted))
            {
                return false;
            }
            // Direct DNS can return different addresses from the failed connection. The socket
            // can pick any of them, so the complete answer must be eligible for a direct check.
            if (resolved is not null && ips.Any(ip => resolved.Any(address => MatchesIp(address, ip) ?? restricted)))
            {
                return false;
            }
            foreach (var meta in failures)
            {
                IPAddress.TryParse(meta.destinationIP, out var address);
                if (processes.Any(p => MatchesProcess(meta, p) ?? restricted)
                    || ips.Any(ip => MatchesIp(address, ip) ?? restricted))
                {
                    return false;
                }
            }
        }
        return true;
    }

    // Unknown matches (e.g. a geosite database held by the core) veto direct probes for
    // restrictive rules. Appending instead of prepending preserves all other rules too.
    internal static bool? MatchesDomain(string pattern, string host)
    {
        var index = pattern.IndexOf(':');
        var value = pattern[(index + 1)..];
        return (index < 0 ? "domain" : pattern[..index].ToLowerInvariant()) switch
        {
            "domain" => host.Equals(value, StringComparison.OrdinalIgnoreCase)
                        || host.EndsWith("." + value, StringComparison.OrdinalIgnoreCase),
            "full" => host.Equals(value, StringComparison.OrdinalIgnoreCase),
            "keyword" => host.Contains(value, StringComparison.OrdinalIgnoreCase),
            _ => null,
        };
    }

    internal static bool? MatchesProcess(MetadataItem meta, string target)
    {
        if (string.IsNullOrWhiteSpace(meta.processPath)
            && (string.IsNullOrWhiteSpace(meta.process) || target.Contains('/') || target.Contains('\\')))
        {
            return null;
        }
        return ConnectionLearningManager.IsSameProcess(meta, target);
    }

    internal static bool? MatchesIp(IPAddress? address, string target)
    {
        if (address is null)
        {
            return null;
        }
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        if (FakeNetworks.Any(network => network.Contains(address)))
        {
            return null;
        }
        if (IPAddress.TryParse(target, out var ip))
        {
            return ip.Equals(address);
        }
        return System.Net.IPNetwork.TryParse(target, out var network) ? network.Contains(address) : null;
    }

    public static bool TryAppend(Config config, List<ConnectionRule>? originalRules, string host,
        IReadOnlyList<MetadataItem> failures, EConnectionMode mode)
    {
        lock (ConnectionRulesManager.RulesLock)
        {
            if (!ReferenceEquals(config.ConnectionRules, originalRules) || !CanProbe(config, host, failures)
                || originalRules?.Any(r => r.Target.Equals(host, StringComparison.OrdinalIgnoreCase)) == true)
            {
                return false;
            }
            config.ConnectionRules = [.. originalRules ?? [], new ConnectionRule
            {
                Target = host, Mode = mode, AutoAddedMode = mode, FallbackActive = mode == EConnectionMode.ZapretThenVpn,
            }];
            return true;
        }
    }

    public sealed record AddedRule(string Id, string Target, EConnectionMode Mode);

    internal static bool IsAutoAdded(ConnectionRule rule) => rule.AutoAddedMode == rule.Mode && rule.Enabled
        && string.IsNullOrEmpty(rule.Server) && string.IsNullOrEmpty(rule.Remarks);

    public static List<AddedRule> AddedRules(Config config)
    {
        lock (ConnectionRulesManager.RulesLock)
        {
            return (config.ConnectionRules ?? []).Where(IsAutoAdded)
                .Select(r => new AddedRule(r.Id, r.Target, r.Mode)).ToList();
        }
    }

    public static bool TryReview(Config config, AddedRule expected, bool keepAsManual)
    {
        lock (ConnectionRulesManager.RulesLock)
        {
            var matches = config.ConnectionRules?.Where(r => r.Id == expected.Id).ToList();
            if (matches is not [var rule] || !AddedRules(config).Contains(expected))
            {
                return false;
            }
            // Replace the list even when keeping a rule. A late watchdog result must not touch the new rule.
            if (keepAsManual)
            {
                var manual = new ConnectionRule
                {
                    Target = rule.Target,
                    Mode = ConnectionRuleCompiler.EffectiveMode(rule),
                };
                config.ConnectionRules = config.ConnectionRules!.Select(r => r == rule ? manual : r).ToList();
            }
            else
            {
                config.ConnectionRules = config.ConnectionRules!.Where(r => r != rule).ToList();
            }
            return true;
        }
    }

    public static async Task<bool> ReviewAndSaveAsync(Config config, AddedRule expected, bool keepAsManual,
        Func<Config, Task<int>> save)
    {
        List<ConnectionRule>? before, reviewed;
        lock (ConnectionRulesManager.RulesLock)
        {
            before = config.ConnectionRules;
            if (!TryReview(config, expected, keepAsManual)) return false;
            reviewed = config.ConnectionRules;
        }
        if (await save(config) == 0) return true;
        lock (ConnectionRulesManager.RulesLock)
        {
            if (ReferenceEquals(config.ConnectionRules, reviewed)) config.ConnectionRules = before;
        }
        return false;
    }
}
