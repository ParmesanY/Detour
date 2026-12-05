using System.Text.Json.Nodes;

namespace ServiceLib.Common;

/// <summary>
/// Sanitizes provider-supplied Xray <c>finalmask</c> blocks, detects existing TCP fragmentation
/// (to prevent double-fragmentation with zapret/winws), and applies Detour's standalone
/// <c>finalmask</c> presets (TLS/REALITY TCP fragment and WireGuard UDP noise).
/// </summary>
public static class FinalmaskHelper
{
    public const string ModeAuto = "auto";
    public const string ModeOverride = "override";
    public const string ModeStrip = "strip";

    public const string PresetOff = "";
    public const string PresetTlsMild = "tls_mild";
    public const string PresetTlsFine = "tls_fine";
    public const string PresetTlsTiny = "tls_tiny";
    public const string PresetWgNoise = "wg_noise";

    public static string NormalizeMode(string? mode) => (mode ?? "").Trim().ToLowerInvariant() switch
    {
        ModeOverride => ModeOverride,
        ModeStrip => ModeStrip,
        _ => ModeAuto,
    };

    public static string NormalizePreset(string? preset) => (preset ?? "").Trim().ToLowerInvariant() switch
    {
        PresetTlsMild => PresetTlsMild,
        PresetTlsFine => PresetTlsFine,
        PresetTlsTiny => PresetTlsTiny,
        PresetWgNoise => PresetWgNoise,
        _ => PresetOff,
    };

    public static bool IsTcpFragmentPreset(string? preset)
        => NormalizePreset(preset) is PresetTlsMild or PresetTlsFine or PresetTlsTiny;

    public static bool HasTcpFragment(string? finalmaskJson)
    {
        if (finalmaskJson.IsNullOrEmpty())
        {
            return false;
        }
        try
        {
            return HasTcpFragment(JsonNode.Parse(finalmaskJson!) as JsonObject);
        }
        catch
        {
            return false;
        }
    }

    public static bool HasTcpFragment(JsonObject? finalmask)
    {
        if (finalmask?["tcp"] is not JsonArray tcp)
        {
            return false;
        }
        foreach (var entry in tcp.OfType<JsonObject>())
        {
            if (entry["type"] is JsonValue v && v.TryGetValue(out string? t)
                && t.Equals("fragment", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static bool HasUdpNoise(JsonObject? finalmask)
    {
        if (finalmask?["udp"] is not JsonArray udp)
        {
            return false;
        }
        foreach (var entry in udp.OfType<JsonObject>())
        {
            if (entry["type"] is JsonValue v && v.TryGetValue(out string? t)
                && t.Equals("noise", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Auto-fixes common provider panel bugs inside <c>finalmask.tcp</c> fragment entries:
    /// 1) <c>"packets": "tlshello"</c> on <c>security == "reality"</c> -> <c>"1-3"</c> (incompatible in Xray).
    /// 2) Legacy <c>"interval"</c> field -> <c>"delay"</c> (Xray finalmask expects <c>delay</c>/<c>delays</c>).
    /// 3) Negative <c>maxSplit</c> clamped to 0.
    /// </summary>
    public static bool Sanitize(JsonObject? finalmask, string? security)
    {
        if (finalmask?["tcp"] is not JsonArray tcp)
        {
            return false;
        }
        var isReality = string.Equals(security, "reality", StringComparison.OrdinalIgnoreCase);
        var changed = false;

        foreach (var entry in tcp.OfType<JsonObject>())
        {
            if (entry["type"] is not JsonValue tv || !tv.TryGetValue(out string? type)
                || !type.Equals("fragment", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (entry["settings"] is not JsonObject settings)
            {
                continue;
            }

            if (isReality && settings["packets"] is JsonValue pv && pv.TryGetValue(out string? packets)
                && packets.Equals("tlshello", StringComparison.OrdinalIgnoreCase))
            {
                settings["packets"] = "1-3";
                changed = true;
            }

            if (settings.TryGetPropertyValue("interval", out var intervalNode))
            {
                var hasDelay = settings["delay"] != null || settings["delays"] != null;
                if (!hasDelay && intervalNode is JsonValue iv && iv.TryGetValue(out string? intervalVal) && intervalVal.IsNotEmpty())
                {
                    settings["delay"] = intervalVal;
                }
                settings.Remove("interval");
                changed = true;
            }

            if (settings["maxSplit"] is JsonValue mv && mv.TryGetValue(out int maxSplit) && maxSplit < 0)
            {
                settings["maxSplit"] = 0;
                changed = true;
            }
        }

        return changed;
    }

    public static JsonObject BuildTcpFragment(string packets, string length, string delay, int maxSplit = 10)
    {
        var settings = new JsonObject
        {
            ["packets"] = packets,
            ["length"] = length,
            ["delay"] = delay,
        };
        if (maxSplit > 0)
        {
            settings["maxSplit"] = maxSplit;
        }
        return new JsonObject
        {
            ["type"] = "fragment",
            ["settings"] = settings,
        };
    }

    /// <summary>
    /// Four random UDP packets (40-70 bytes, 1-5 ms apart) before WireGuard handshake,
    /// equivalent to AmneziaWG Jc=4/Jmin=40/Jmax=70 for plain WireGuard servers (e.g. Proton VPN).
    /// </summary>
    public static JsonObject BuildWireGuardUdpNoise() => new()
    {
        ["type"] = "noise",
        ["settings"] = new JsonObject
        {
            ["noise"] = new JsonArray(
                new JsonObject { ["rand"] = "40-70", ["delay"] = "1-5" },
                new JsonObject { ["rand"] = "40-70", ["delay"] = "1-5" },
                new JsonObject { ["rand"] = "40-70", ["delay"] = "1-5" },
                new JsonObject { ["rand"] = "40-70", ["delay"] = "1-5" }
            ),
        },
    };

    private static JsonObject? BuildPresetTcpFragment(string presetId, string? security)
    {
        var packets = "1-3";
        return presetId switch
        {
            PresetTlsMild => BuildTcpFragment(packets, "50-100", "10-20", 10),
            PresetTlsFine => BuildTcpFragment(packets, "10-20", "10-20", 10),
            PresetTlsTiny => BuildTcpFragment(packets, "3-8", "1-5", 20),
            _ => null,
        };
    }

    /// <summary>
    /// Applies Detour's Finalmask policy (<paramref name="mode"/> + <paramref name="presetId"/>) to an outbound's
    /// <c>finalmask</c> object. Non-fragment masks (e.g. Hysteria2 <c>quicParams</c>, mKCP, salamander) are always preserved.
    /// </summary>
    public static JsonObject? ApplyPolicy(
        JsonObject? existing,
        string? security,
        bool isWireGuard,
        string? mode,
        string? presetId,
        out bool changed)
    {
        changed = false;
        var normMode = NormalizeMode(mode);
        var normPreset = NormalizePreset(presetId);
        var isTlsOrReality = string.Equals(security, "tls", StringComparison.OrdinalIgnoreCase)
            || string.Equals(security, "reality", StringComparison.OrdinalIgnoreCase);

        if (normMode == ModeStrip)
        {
            if (existing == null)
            {
                return null;
            }
            if (RemoveArrayEntries(existing, "tcp", "fragment"))
            {
                changed = true;
            }
            return existing.Count == 0 ? null : existing;
        }

        if (existing != null && Sanitize(existing, security))
        {
            changed = true;
        }

        if (normMode == ModeOverride)
        {
            if (isTlsOrReality && existing != null && RemoveArrayEntries(existing, "tcp", "fragment"))
            {
                changed = true;
            }
            if (isWireGuard && normPreset == PresetWgNoise && existing != null && RemoveArrayEntries(existing, "udp", "noise"))
            {
                changed = true;
            }
        }

        // Inject selected TCP fragment preset on TLS/REALITY outbounds when none exists (or after override).
        if (isTlsOrReality && IsTcpFragmentPreset(normPreset) && !HasTcpFragment(existing))
        {
            var mask = BuildPresetTcpFragment(normPreset, security);
            if (mask != null)
            {
                existing ??= new JsonObject();
                var tcp = existing["tcp"] as JsonArray ?? new JsonArray();
                tcp.Add(mask);
                existing["tcp"] = tcp;
                changed = true;
            }
        }

        // Inject WireGuard UDP noise preset on WireGuard outbounds when selected and none exists.
        if (isWireGuard && normPreset == PresetWgNoise && !HasUdpNoise(existing))
        {
            existing ??= new JsonObject();
            var udp = existing["udp"] as JsonArray ?? new JsonArray();
            udp.Add(BuildWireGuardUdpNoise());
            existing["udp"] = udp;
            changed = true;
        }

        return existing is { Count: > 0 } ? existing : null;
    }

    private static bool RemoveArrayEntries(JsonObject finalmask, string scope, string typeName)
    {
        if (finalmask[scope] is not JsonArray arr)
        {
            return false;
        }
        var removed = false;
        for (var i = arr.Count - 1; i >= 0; i--)
        {
            if (arr[i] is JsonObject o && o["type"] is JsonValue tv && tv.TryGetValue(out string? t)
                && t.Equals(typeName, StringComparison.OrdinalIgnoreCase))
            {
                arr.RemoveAt(i);
                removed = true;
            }
        }
        if (removed && arr.Count == 0)
        {
            finalmask.Remove(scope);
        }
        return removed;
    }
}