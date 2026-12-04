package com.v2ray.ang.detour

import com.v2ray.ang.AppConfig
import com.v2ray.ang.handler.MmkvManager

enum class ByeDpiMode(val key: String) {
    OFF("off"),
    SELECTIVE("selective"),
    STANDALONE("standalone");

    companion object {
        fun fromKey(key: String?): ByeDpiMode =
            entries.firstOrNull { it.key.equals(key, ignoreCase = true) } ?: OFF
    }
}

data class ByeDpiPreset(
    val id: String,
    val args: String,
)

data class XrayFragmentPreset(
    val id: String,
    val enabled: Boolean,
    val packets: String,
    val length: String,
    val interval: String,
    val maxSplit: String,
)

/**
 * Configuration, presets, and argument sanitization for built-in ByeDPI (ciadpi) without root,
 * plus quick Russian-ISP presets for Xray's own TLS fragmentation.
 */
object ByeDpiConfig {
    const val PREF_MODE = "detour_byedpi_mode"
    const val PREF_PRESET_ID = "detour_byedpi_preset"
    const val PREF_CUSTOM_ARGS = "detour_byedpi_custom_args"
    const val PREF_ACTIVE_PORT = "detour_byedpi_active_port"

    const val PRESET_AUTO = "auto"
    const val PRESET_YT_DISCORD = "yt_discord"
    const val PRESET_MOBILE = "mobile"
    const val PRESET_TLS_SOFT = "tls_soft"
    const val PRESET_CUSTOM = "custom"

    val PRESETS: List<ByeDpiPreset> = listOf(
        ByeDpiPreset(
            id = PRESET_AUTO,
            args = "--disorder 1 --auto=torst --tlsrec 1+s",
        ),
        ByeDpiPreset(
            id = PRESET_YT_DISCORD,
            args = "--split 1 --disorder 3+s --mod-http=h,d --auto=torst --tlsrec 1+s",
        ),
        ByeDpiPreset(
            id = PRESET_MOBILE,
            args = "--oob 1 --tlsrec 1+s --auto=torst --disorder 1 --fake -1 --ttl 8",
        ),
        ByeDpiPreset(
            id = PRESET_TLS_SOFT,
            args = "--tlsrec 1+s --split 2 --auto=torst",
        ),
    )

    const val FRAG_OFF = "off"
    const val FRAG_SOFT = "soft"
    const val FRAG_TSPU = "tspu"
    const val FRAG_MOBILE = "mobile"

    val FRAGMENT_PRESETS: List<XrayFragmentPreset> = listOf(
        XrayFragmentPreset(FRAG_OFF, enabled = false, packets = "tlshello", length = "50-100", interval = "10-20", maxSplit = "10"),
        XrayFragmentPreset(FRAG_SOFT, enabled = true, packets = "tlshello", length = "50-100", interval = "10-20", maxSplit = "10"),
        XrayFragmentPreset(FRAG_TSPU, enabled = true, packets = "1-3", length = "10-30", interval = "5-15", maxSplit = "15"),
        XrayFragmentPreset(FRAG_MOBILE, enabled = true, packets = "1-2", length = "5-15", interval = "5-10", maxSplit = "20"),
    )

    /**
     * Explicit domain list for Selective ByeDPI mode (no geosite dependency so Xray config
     * stays valid even with minimal or outdated geosite.dat).
     */
    val SELECTIVE_DOMAINS: List<String> = listOf(
        "domain:youtube.com",
        "domain:youtu.be",
        "domain:googlevideo.com",
        "domain:ytimg.com",
        "domain:ggpht.com",
        "domain:youtubei.googleapis.com",
        "domain:yt3.ggpht.com",
        "domain:discord.com",
        "domain:discord.gg",
        "domain:discordapp.com",
        "domain:discordapp.net",
        "domain:discord.media",
        "domain:discordcdn.com",
        "domain:instagram.com",
        "domain:cdninstagram.com",
        "domain:fbcdn.net",
        "domain:facebook.com",
        "domain:x.com",
        "domain:twitter.com",
        "domain:twimg.com",
        "domain:t.co",
        "domain:soundcloud.com",
        "domain:sndcdn.com",
        "domain:vimeo.com",
        "domain:medium.com",
        "domain:rutracker.org",
    )

    /** Flags taking a separate value that must never be overridden by user args. */
    private val BLOCKED_VALUE_FLAGS = setOf("-i", "--ip", "-p", "--port", "-P", "--pidfile")

    /** Standalone flags that must never be passed (daemonizing, transparent proxy). */
    private val BLOCKED_BARE_FLAGS = setOf("-D", "--daemon", "-E", "--transparent")

    private val BLOCKED_PREFIXES = listOf("--ip=", "--port=", "--pidfile=")

    fun mode(): ByeDpiMode = ByeDpiMode.fromKey(MmkvManager.decodeSettingsString(PREF_MODE))

    fun setMode(mode: ByeDpiMode) {
        MmkvManager.encodeSettings(PREF_MODE, mode.key)
    }

    fun isEnabled(): Boolean = mode() != ByeDpiMode.OFF

    fun isSelective(): Boolean = mode() == ByeDpiMode.SELECTIVE

    fun isStandalone(): Boolean = mode() == ByeDpiMode.STANDALONE

    fun presetId(): String =
        MmkvManager.decodeSettingsString(PREF_PRESET_ID)?.takeIf { it.isNotBlank() } ?: PRESET_AUTO

    fun setPresetId(id: String) {
        MmkvManager.encodeSettings(PREF_PRESET_ID, id)
    }

    fun customArgs(): String =
        MmkvManager.decodeSettingsString(PREF_CUSTOM_ARGS).orEmpty()

    fun setCustomArgs(args: String) {
        MmkvManager.encodeSettings(PREF_CUSTOM_ARGS, args.trim())
    }

    fun effectiveArgs(): String {
        val id = presetId()
        if (id == PRESET_CUSTOM) {
            val custom = customArgs().trim()
            if (custom.isNotEmpty()) return custom
        }
        return PRESETS.firstOrNull { it.id == id }?.args ?: PRESETS.first().args
    }

    fun activePort(): Int =
        MmkvManager.decodeSettingsString(PREF_ACTIVE_PORT)?.toIntOrNull()?.takeIf { it in 1..65535 } ?: 0

    fun setActivePort(port: Int) {
        MmkvManager.encodeSettings(PREF_ACTIVE_PORT, port.coerceIn(0, 65535).toString())
    }

    fun detectFragmentPresetId(): String {
        if (!MmkvManager.decodeSettingsBool(AppConfig.PREF_FRAGMENT_ENABLED, false)) {
            return FRAG_OFF
        }
        val packets = MmkvManager.decodeSettingsString(AppConfig.PREF_FRAGMENT_PACKETS) ?: "tlshello"
        val length = MmkvManager.decodeSettingsString(AppConfig.PREF_FRAGMENT_LENGTH) ?: "50-100"
        val interval = MmkvManager.decodeSettingsString(AppConfig.PREF_FRAGMENT_INTERVAL) ?: "10-20"
        return FRAGMENT_PRESETS.firstOrNull {
            it.enabled && it.packets == packets && it.length == length && it.interval == interval
        }?.id ?: FRAG_TSPU
    }

    fun applyFragmentPreset(presetId: String) {
        val preset = FRAGMENT_PRESETS.firstOrNull { it.id == presetId } ?: return
        MmkvManager.encodeSettings(AppConfig.PREF_FRAGMENT_ENABLED, preset.enabled)
        if (preset.enabled) {
            MmkvManager.encodeSettings(AppConfig.PREF_FRAGMENT_PACKETS, preset.packets)
            MmkvManager.encodeSettings(AppConfig.PREF_FRAGMENT_LENGTH, preset.length)
            MmkvManager.encodeSettings(AppConfig.PREF_FRAGMENT_INTERVAL, preset.interval)
            MmkvManager.encodeSettings(AppConfig.PREF_FRAGMENT_MAXSPLIT, preset.maxSplit)
        }
    }

    /**
     * Splits raw user arguments safely and removes bind-address, port, daemon, and pidfile flags
     * (including attached short forms like `-i0.0.0.0` or `-p10808` and `--ip=...`).
     */
    fun sanitizeExtraArgs(raw: String): List<String> {
        val tokens = tokenizeArgs(raw)
        val result = ArrayList<String>(tokens.size)
        var skipNext = false
        for (token in tokens) {
            if (skipNext) {
                skipNext = false
                continue
            }
            if (token.any { it == '\r' || it == '\n' || it == '\u0000' }) {
                continue
            }
            if (token in BLOCKED_VALUE_FLAGS) {
                skipNext = true
                continue
            }
            if (token in BLOCKED_BARE_FLAGS) {
                continue
            }
            if (BLOCKED_PREFIXES.any { token.startsWith(it, ignoreCase = true) }) {
                continue
            }
            // Attached short flags: -i0.0.0.0, -p10808, -P/tmp/pid
            if (token.length > 2 && token[0] == '-' && (token[1] == 'i' || token[1] == 'p' || token[1] == 'P')) {
                continue
            }
            result.add(token)
        }
        return result
    }

    /**
     * Builds the full ciadpi argument list, always pinning the listener to 127.0.0.1:<port>.
     */
    fun buildCommandArgs(port: Int, rawArgs: String): List<String> {
        require(port in 1..65535) { "Invalid port: $port" }
        val sanitized = sanitizeExtraArgs(rawArgs).ifEmpty {
            sanitizeExtraArgs(PRESETS.first().args)
        }
        return listOf("--ip", AppConfig.LOOPBACK, "--port", port.toString()) + sanitized
    }

    internal fun tokenizeArgs(raw: String): List<String> {
        val tokens = mutableListOf<String>()
        val cur = StringBuilder()
        var quote: Char? = null
        var i = 0
        while (i < raw.length) {
            val ch = raw[i]
            when {
                quote != null -> {
                    if (ch == quote) {
                        quote = null
                    } else if (ch == '\\' && quote == '"' && i + 1 < raw.length) {
                        cur.append(raw[++i])
                    } else {
                        cur.append(ch)
                    }
                }
                ch == '\'' || ch == '"' -> quote = ch
                ch.isWhitespace() -> {
                    if (cur.isNotEmpty()) {
                        tokens.add(cur.toString())
                        cur.setLength(0)
                    }
                }
                else -> cur.append(ch)
            }
            i++
        }
        if (cur.isNotEmpty()) {
            tokens.add(cur.toString())
        }
        return tokens
    }
}