namespace ServiceLib.Common;

/// <summary>Bound the time a transient failed sample can exclude an entire group in an imported Xray profile.</summary>
internal static class CustomConfigObservatory
{
    // Limit this to the imported single-sample HEAD preset reproduced on Xray 26.11.9.
    // Keep the sample count: changing the window also changes leastLoad's failure tolerance.
    internal static bool Adjust(JsonObject root)
    {
        if (root["burstObservatory"] is not JsonObject burst ||
            burst["pingConfig"] is not JsonObject ping ||
            burst["subjectSelector"] is not JsonArray monitored ||
            root["routing"] is not JsonObject routing || routing["balancers"] is not JsonArray groups ||
            root["outbounds"] is not JsonArray outbounds)
        {
            return false;
        }

        if (IsSinglePool(groups, ping) && groups[0] is JsonObject pool && routing["rules"] is JsonArray rules)
            return BlockDirectFallback(pool, rules, outbounds);

        if (!IsPreset(ping, "3s", "2m") && !IsPreset(ping, "3s", "120s")) return false;

        // The multi-pool preset keeps its existing VPN fallback.
        var observed = outbounds.OfType<JsonObject>()
            .Select(o => o["tag"]?.ToString())
            .OfType<string>()
            .Where(tag => Matches(monitored, tag))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (!groups.OfType<JsonObject>().Any(group =>
                group["strategy"] is JsonObject strategy && strategy["type"]?.ToString() is ("leastPing" or "leastLoad")
                && group["selector"] is JsonArray candidates
                && observed.Count(tag => Matches(candidates, tag)) >= 2))
        {
            return false;
        }

        // A successful handshake can take longer than 3 s. Retry sooner after a real outage.
        ping["timeout"] = "6s";
        ping["interval"] = "1m";
        return true;
    }

    internal static bool IsSinglePool(JsonArray groups, JsonObject ping) =>
        groups.Count == 1 && IsPreset(ping, "3s", "1m", "http://www.gstatic.com/generate_204");

    internal static string? DefaultGroup(JsonArray rules) =>
        rules.LastOrDefault() is JsonObject main && main.All(p => p.Key is "type" or "ruleTag" or "balancerTag" or "network")
        && main["network"]?.ToString() is (null or "tcp,udp" or "udp,tcp" or "tcp")
            ? main["balancerTag"]?.ToString() : null;

    // Apply before Xray starts, even if the group is empty or the active monitor is unavailable.
    // Removing fallbackTag can send traffic to the first outbound, which may itself be direct.
    private static bool BlockDirectFallback(JsonObject pool, JsonArray rules, JsonArray exits)
    {
        if (pool["tag"]?.ToString() is not { Length: > 0 } tag || tag != DefaultGroup(rules)
            || pool["strategy"] is not JsonObject strategy || strategy["type"]?.ToString() != "leastLoad"
            || pool["selector"] is not JsonArray { Count: > 0 } selectors
            || selectors.Any(s => s is not JsonValue v || !v.TryGetValue<string>(out var prefix) || string.IsNullOrEmpty(prefix))
            || pool["fallbackTag"]?.ToString() is not { Length: > 0 } fallback)
            return false;

        var outbounds = exits.OfType<JsonObject>().ToArray();
        var matches = outbounds.Where(o => o["tag"]?.ToString() == fallback).ToArray();
        if (matches.Length != 1 || matches[0]["protocol"]?.ToString() != "freedom"
            || matches[0]["proxySettings"] != null
            || (matches[0]["settings"] as JsonObject)?["redirect"] != null
            || ((matches[0]["streamSettings"] as JsonObject)?["sockopt"] as JsonObject)?["dialerProxy"] != null)
            return false;
        // A mixed pool can select direct intentionally. Do not silently change its policy.
        if (outbounds.Any(o => o["tag"]?.ToString() is { } name && Matches(selectors, name)
            && o["protocol"]?.ToString() is not ("vless" or "hysteria"))) return false;

        var deny = fallback + "-detour-deny";
        while (outbounds.Any(o => o["tag"]?.ToString() == deny)) deny += "-";
        exits.Add(new JsonObject { ["tag"] = deny, ["protocol"] = "blackhole" });
        pool["fallbackTag"] = deny;
        return true;
    }

    internal static bool IsPreset(JsonObject ping, string timeout, string interval,
        string destination = "https://www.gstatic.com/generate_204") =>
        ping["sampling"] is JsonValue sampling && sampling.TryGetValue<int>(out var n) && n == 1 &&
        ping["destination"]?.ToString() == destination &&
        ping["httpMethod"]?.ToString() is (null or "" or "HEAD") &&
        ping["connectivity"]?.ToString() is (null or "") &&
        ping["timeout"]?.ToString() == timeout && ping["interval"]?.ToString() == interval;

    internal static bool Matches(JsonArray prefixes, string tag) =>
        prefixes.OfType<JsonValue>().Any(p => p.TryGetValue<string>(out var prefix) &&
            !string.IsNullOrEmpty(prefix) && tag.StartsWith(prefix, StringComparison.Ordinal));
}
