namespace ServiceLib.Common;

/// <summary>
/// VPN fragmentation strategies for custom (full JSON) Xray configs, which the client otherwise runs as-is:
/// adds Xray's fragment mask to every TLS/REALITY proxy outbound, and builds a test copy with a single
/// local SOCKS inbound for the strategy picker.
/// </summary>
public static class CustomConfigFragment
{
    private static readonly JsonDocumentOptions _readOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly string[] _notProxies = ["freedom", "blackhole", "dns", "loopback"];

    private static JsonObject? Parse(string? json)
    {
        if (json.IsNullOrEmpty())
        {
            return null;
        }
        try
        {
            return JsonNode.Parse(json!, documentOptions: _readOptions) as JsonObject;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>A sing-box config has no "inbounds"/"outbounds" with Xray "protocol" fields.</summary>
    public static bool IsXray(string? json)
        => Parse(json)?["outbounds"] is JsonArray outbounds && outbounds.OfType<JsonObject>().Any(o => o["protocol"] != null);

    private static IEnumerable<JsonObject> ProxyOutbounds(JsonObject root)
        => (root["outbounds"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(o => o["protocol"]?.GetValue<string>() is { } p && !_notProxies.Contains(p, StringComparer.OrdinalIgnoreCase));

    /// <summary>True when any proxy outbound in the custom Xray JSON already defines a TCP fragment finalmask.</summary>
    public static bool HasTcpFragment(string? json)
    {
        var root = Parse(json);
        if (root == null)
        {
            return false;
        }
        foreach (var ob in ProxyOutbounds(root))
        {
            if (ob["streamSettings"] is JsonObject stream
                && FinalmaskHelper.HasTcpFragment(stream["finalmask"] as JsonObject))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Returns the config with the fragment mask added (unchanged when there is nothing to add or it isn't Xray JSON).</summary>
    public static string Apply(string json, VpnStrategy strategy)
        => ApplyPolicy(json, FinalmaskHelper.ModeAuto, FinalmaskHelper.PresetOff, strategy);

    /// <summary>
    /// Applies health check timing to the generated Xray copy, fixes provider <c>finalmask</c> mistakes,
    /// applies Detour's standalone Finalmask mode/preset, and optionally layers a non-winws <paramref name="strategy"/>.
    /// </summary>
    public static string ApplyPolicy(string json, string? finalmaskMode, string? finalmaskPreset, VpnStrategy? strategy = null)
    {
        var root = Parse(json);
        if (root == null)
        {
            return json;
        }
        var normMode = FinalmaskHelper.NormalizeMode(finalmaskMode);
        var changed = CustomConfigObservatory.Adjust(root);

        foreach (var ob in ProxyOutbounds(root))
        {
            var protocol = ob["protocol"]?.GetValue<string>() ?? "";
            var isWireGuard = protocol.Equals("wireguard", StringComparison.OrdinalIgnoreCase);
            var stream = ob["streamSettings"] as JsonObject;
            var security = stream?["security"]?.GetValue<string>();
            var hasDialerProxy = stream?["sockopt"]?["dialerProxy"] is JsonValue;

            if (stream != null || (isWireGuard && FinalmaskHelper.NormalizePreset(finalmaskPreset) == FinalmaskHelper.PresetWgNoise))
            {
                var existing = stream?["finalmask"] as JsonObject;
                var updated = FinalmaskHelper.ApplyPolicy(existing, security, isWireGuard, normMode, finalmaskPreset, out var policyChanged);
                if (policyChanged)
                {
                    stream ??= new JsonObject();
                    if (updated != null)
                    {
                        stream["finalmask"] = updated;
                    }
                    else
                    {
                        stream.Remove("finalmask");
                    }
                    ob["streamSettings"] = stream;
                    changed = true;
                }
            }

            if (normMode == FinalmaskHelper.ModeStrip
                || strategy is not { UsesWinws: false, UsesTransport: false }
                || stream == null
                || hasDialerProxy
                || security is not ("tls" or "reality"))
            {
                continue;
            }

            var mask = stream["finalmask"] as JsonObject ?? [];
            var tcp = mask["tcp"] as JsonArray ?? [];
            if (tcp.Count > 0)
            {
                continue; // provider or FinalmaskPreset already set a TCP mask
            }
            // Xray's "tlshello" fragment is incompatible with REALITY: cut the first writes instead.
            var packets = security == "reality" && strategy.Packets == "tlshello" ? "1-3" : strategy.Packets;
            tcp.Add(new JsonObject
            {
                ["type"] = "fragment",
                ["settings"] = new JsonObject
                {
                    ["packets"] = packets,
                    ["lengths"] = new JsonArray(strategy.Lengths),
                    ["delays"] = new JsonArray(strategy.Delays),
                    ["maxSplit"] = int.TryParse(strategy.MaxSplit, out var ms) ? ms : 0,
                },
            });
            mask["tcp"] = tcp;
            stream["finalmask"] = mask;
            changed = true;
        }
        return changed ? root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) : json;
    }

    /// <summary>First proxy server address and port, for the plain reachability check.</summary>
    public static (string Host, int Port)? FirstServer(string? json)
        => AllServers(json, maxCount: 1).FirstOrDefault() is { Host.Length: > 0 } s ? s : null;

    /// <summary>All distinct proxy server endpoints in a custom Xray JSON (including balancer nodes).</summary>
    public static List<(string Host, int Port)> AllServers(string? json, int maxCount = 32)
    {
        var list = new List<(string Host, int Port)>();
        var root = Parse(json);
        if (root == null)
        {
            return list;
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ob in ProxyOutbounds(root))
        {
            var settings = ob["settings"] as JsonObject;
            var server = settings?["vnext"]?[0] ?? settings?["servers"]?[0] ?? settings;
            if (server?["address"] is JsonValue a && a.TryGetValue(out string? host) && host.IsNotEmpty()
                && server["port"] is JsonValue p && p.TryGetValue(out int port) && port > 0)
            {
                var key = $"{host}:{port}";
                if (seen.Add(key))
                {
                    list.Add((host!, port));
                    if (list.Count >= maxCount)
                    {
                        break;
                    }
                }
            }
        }
        return list;
    }

    /// <summary>
    /// A copy to run as a test core: the user's inbounds are replaced by one SOCKS inbound on the given
    /// port (keeping the first inbound's tag, so routing rules by inbound still match), logs are quiet.
    /// </summary>
    public static string? BuildTestConfig(string json, int socksPort, VpnStrategy? strategy)
    {
        var root = Parse(strategy == null ? json : Apply(json, strategy));
        if (root == null)
        {
            return null;
        }
        // The baseline test skips ApplyPolicy. Use the same group health checks as the running profile.
        if (strategy == null) CustomConfigObservatory.Adjust(root);
        var tag = (root["inbounds"] as JsonArray)?.OfType<JsonObject>()
            .FirstOrDefault(i => i["protocol"]?.GetValue<string>() is "socks" or "mixed" or "http")?["tag"]?.GetValue<string>() ?? "socks";
        root["inbounds"] = new JsonArray(new JsonObject
        {
            ["tag"] = tag,
            ["listen"] = "127.0.0.1",
            ["port"] = socksPort,
            ["protocol"] = "socks",
            ["settings"] = new JsonObject { ["udp"] = true },
        });
        root["log"] = new JsonObject { ["loglevel"] = "warning" };
        // These would listen on the same ports as the running core.
        root.Remove("metrics");
        (root["api"] as JsonObject)?.Remove("listen");
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
}
