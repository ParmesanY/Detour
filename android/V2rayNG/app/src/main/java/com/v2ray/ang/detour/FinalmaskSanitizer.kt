package com.v2ray.ang.detour

import com.google.gson.JsonArray
import com.google.gson.JsonObject
import com.v2ray.ang.handler.MmkvManager

/**
 * Sanitizes provider-supplied Xray `finalmask` objects (both URI `fm=` and full Custom JSON
 * subscriptions) and applies Detour's Finalmask policy + optional WireGuard UDP noise masking.
 */
object FinalmaskSanitizer {

    const val PREF_FINALMASK_MODE = "detour_finalmask_mode"
    const val PREF_WG_UDP_NOISE = "detour_wg_udp_noise"

    const val MODE_AUTO = "auto"
    const val MODE_OVERRIDE = "override"
    const val MODE_STRIP = "strip"

    private val NON_PROXY_PROTOCOLS = setOf("freedom", "blackhole", "dns", "loopback")

    fun normalizeMode(raw: String?): String = when (raw?.trim()?.lowercase()) {
        MODE_OVERRIDE -> MODE_OVERRIDE
        MODE_STRIP -> MODE_STRIP
        else -> MODE_AUTO
    }

    fun mode(): String = runCatching {
        normalizeMode(MmkvManager.decodeSettingsString(PREF_FINALMASK_MODE))
    }.getOrDefault(MODE_AUTO)

    fun setMode(value: String) {
        runCatching { MmkvManager.encodeSettings(PREF_FINALMASK_MODE, normalizeMode(value)) }
    }

    fun isWgUdpNoiseEnabled(): Boolean = runCatching {
        MmkvManager.decodeSettingsBool(PREF_WG_UDP_NOISE, false)
    }.getOrDefault(false)

    fun setWgUdpNoiseEnabled(enabled: Boolean) {
        runCatching { MmkvManager.encodeSettings(PREF_WG_UDP_NOISE, enabled) }
    }

    fun hasTcpFragment(finalmask: JsonObject?): Boolean {
        val tcp = finalmask?.get("tcp")?.takeIf { it.isJsonArray }?.asJsonArray ?: return false
        for (el in tcp) {
            val obj = el.takeIf { it.isJsonObject }?.asJsonObject ?: continue
            val type = obj.get("type")?.takeIf { it.isJsonPrimitive }?.asString ?: continue
            if (type.equals("fragment", ignoreCase = true)) {
                return true
            }
        }
        return false
    }

    fun hasUdpNoise(finalmask: JsonObject?): Boolean {
        val udp = finalmask?.get("udp")?.takeIf { it.isJsonArray }?.asJsonArray ?: return false
        for (el in udp) {
            val obj = el.takeIf { it.isJsonObject }?.asJsonObject ?: continue
            val type = obj.get("type")?.takeIf { it.isJsonPrimitive }?.asString ?: continue
            if (type.equals("noise", ignoreCase = true)) {
                return true
            }
        }
        return false
    }

    /**
     * Auto-fixes common provider mistakes inside `finalmask.tcp` fragment entries:
     * 1) `"packets": "tlshello"` on REALITY -> `"1-3"` (incompatible in Xray).
     * 2) Legacy `"interval"` -> `"delay"` (Xray finalmask expects `delay` / `delays`).
     * 3) Negative `maxSplit` clamped to `0`.
     */
    fun sanitize(finalmask: JsonObject?, security: String?): Boolean {
        val tcp = finalmask?.get("tcp")?.takeIf { it.isJsonArray }?.asJsonArray ?: return false
        val isReality = security.equals("reality", ignoreCase = true)
        var changed = false

        for (el in tcp) {
            val obj = el.takeIf { it.isJsonObject }?.asJsonObject ?: continue
            val type = obj.get("type")?.takeIf { it.isJsonPrimitive }?.asString ?: continue
            if (!type.equals("fragment", ignoreCase = true)) continue
            val settings = obj.get("settings")?.takeIf { it.isJsonObject }?.asJsonObject ?: continue

            if (isReality) {
                val packets = settings.get("packets")?.takeIf { it.isJsonPrimitive }?.asString
                if (packets.equals("tlshello", ignoreCase = true)) {
                    settings.addProperty("packets", "1-3")
                    changed = true
                }
            }

            if (settings.has("interval")) {
                val hasDelay = settings.has("delay") || settings.has("delays")
                val intervalVal = settings.get("interval")
                    ?.takeIf { it.isJsonPrimitive }?.asString?.trim()
                if (!hasDelay && !intervalVal.isNullOrEmpty()) {
                    settings.addProperty("delay", intervalVal)
                }
                settings.remove("interval")
                changed = true
            }

            val maxSplitEl = settings.get("maxSplit")
            if (maxSplitEl != null && maxSplitEl.isJsonPrimitive && maxSplitEl.asJsonPrimitive.isNumber) {
                if (maxSplitEl.asInt < 0) {
                    settings.addProperty("maxSplit", 0)
                    changed = true
                }
            }
        }
        return changed
    }

    fun stripTcpFragments(finalmask: JsonObject?): Boolean =
        removeScopeEntries(finalmask, "tcp", "fragment")

    fun buildWireGuardNoiseMask(): JsonObject {
        val noiseArr = JsonArray()
        repeat(4) {
            val item = JsonObject()
            item.addProperty("rand", "40-70")
            item.addProperty("delay", "1-5")
            noiseArr.add(item)
        }
        val settings = JsonObject()
        settings.add("noise", noiseArr)
        val mask = JsonObject()
        mask.addProperty("type", "noise")
        mask.add("settings", settings)
        return mask
    }

    /**
     * Applies Finalmask policy to a single outbound's parsed `finalmask` JSON object.
     * Non-fragment masks (e.g. Hysteria2 `quicParams`, mKCP, salamander) are preserved.
     */
    fun applyToFinalMask(
        existing: JsonObject?,
        security: String?,
        isWireGuard: Boolean,
        mode: String = mode(),
        wgNoise: Boolean = isWgUdpNoiseEnabled(),
    ): JsonObject? {
        val normMode = normalizeMode(mode)
        val target = existing?.deepCopy()

        when (normMode) {
            MODE_STRIP -> {
                if (target != null) {
                    removeScopeEntries(target, "tcp", "fragment")
                }
            }
            MODE_OVERRIDE -> {
                if (target != null) {
                    sanitize(target, security)
                    if (security.equals("tls", ignoreCase = true) || security.equals("reality", ignoreCase = true)) {
                        removeScopeEntries(target, "tcp", "fragment")
                    }
                }
            }
            else -> {
                if (target != null) {
                    sanitize(target, security)
                }
            }
        }

        var result = target?.takeIf { it.entrySet().isNotEmpty() }

        if (isWireGuard && wgNoise && normMode != MODE_STRIP && !hasUdpNoise(result)) {
            val obj = result ?: JsonObject()
            val udp = obj.get("udp")?.takeIf { it.isJsonArray }?.asJsonArray ?: JsonArray()
            udp.add(buildWireGuardNoiseMask())
            obj.add("udp", udp)
            result = obj
        }

        return result
    }

    /**
     * Auto-fixes every proxy outbound inside a full Custom Xray JSON config
     * (e.g. Happ / v2rayNG balancer subscriptions).
     */
    fun applyToCustomConfig(
        root: JsonObject,
        mode: String = mode(),
        wgNoise: Boolean = isWgUdpNoiseEnabled(),
    ): Boolean {
        val outbounds = root.get("outbounds")?.takeIf { it.isJsonArray }?.asJsonArray ?: return false
        val normMode = normalizeMode(mode)
        var changed = false

        for (el in outbounds) {
            val ob = el.takeIf { it.isJsonObject }?.asJsonObject ?: continue
            val protocol = ob.get("protocol")?.takeIf { it.isJsonPrimitive }?.asString ?: continue
            if (protocol.lowercase() in NON_PROXY_PROTOCOLS) continue

            val isWireGuard = protocol.equals("wireguard", ignoreCase = true)
            val stream = ob.get("streamSettings")?.takeIf { it.isJsonObject }?.asJsonObject
            val security = stream?.get("security")?.takeIf { it.isJsonPrimitive }?.asString
            val existingFm = stream?.get("finalmask")?.takeIf { it.isJsonObject }?.asJsonObject

            if (existingFm == null && !(isWireGuard && wgNoise && normMode != MODE_STRIP)) {
                continue
            }

            val updatedFm = applyToFinalMask(existingFm, security, isWireGuard, normMode, wgNoise)
            if (updatedFm != existingFm) {
                val targetStream = stream ?: JsonObject().also { ob.add("streamSettings", it) }
                if (updatedFm != null) {
                    targetStream.add("finalmask", updatedFm)
                } else {
                    targetStream.remove("finalmask")
                }
                changed = true
            }
        }
        return changed
    }

    private fun removeScopeEntries(finalmask: JsonObject?, scope: String, typeName: String): Boolean {
        val arr = finalmask?.get(scope)?.takeIf { it.isJsonArray }?.asJsonArray ?: return false
        var removed = false
        for (i in arr.size() - 1 downTo 0) {
            val obj = arr[i].takeIf { it.isJsonObject }?.asJsonObject ?: continue
            val type = obj.get("type")?.takeIf { it.isJsonPrimitive }?.asString ?: continue
            if (type.equals(typeName, ignoreCase = true)) {
                arr.remove(i)
                removed = true
            }
        }
        if (removed && arr.size() == 0) {
            finalmask.remove(scope)
        }
        return removed
    }
}