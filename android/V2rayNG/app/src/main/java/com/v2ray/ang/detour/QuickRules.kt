package com.v2ray.ang.detour

import com.v2ray.ang.AppConfig
import com.v2ray.ang.dto.CoreConfigContext
import com.v2ray.ang.dto.V2rayConfig
import com.v2ray.ang.handler.MmkvManager
import com.v2ray.ang.util.JsonUtil
import java.net.IDN
import java.util.Locale

enum class SiteAction(val key: String) {
    DEFAULT("default"),
    VPN("proxy"),
    BYEDPI("byedpi"),
    DIRECT("direct"),
    BLOCK("block");

    companion object {
        fun fromKey(key: String?): SiteAction =
            entries.firstOrNull { it.key.equals(key, ignoreCase = true) } ?: DEFAULT
    }
}

data class ServicePreset(
    val id: String,
    val domains: List<String>,
)

data class CustomSiteRule(
    val domain: String,
    val action: String,
)

/**
 * Simple per-site and per-service routing overrides (VPN / ByeDPI / Direct / Block) without
 * editing raw Xray routing JSON. Pure compilation helpers are unit-tested independently of MMKV.
 */
object QuickRules {

    private const val PREF_SERVICE_OVERRIDES = "detour_quick_service_rules"
    private const val PREF_CUSTOM_RULES = "detour_quick_custom_rules"
    const val PREF_ADBLOCK_ENABLED = "detour_adblock_enabled"

    /** Curated pure ad & tracker domains (zero geosite.dat dependency so Xray always starts cleanly). */
    val ADBLOCK_DOMAINS: List<String> = listOf(
        "doubleclick.net",
        "googlesyndication.com",
        "googleadservices.com",
        "adservice.google.com",
        "pagead2.googlesyndication.com",
        "google-analytics.com",
        "ads.youtube.com",
        "an.yandex.ru",
        "ads.adfox.ru",
        "adfox.yandex.ru",
        "ad.mail.ru",
        "r.mradx.net",
        "ads.vk.com",
        "unityads.unity3d.com",
        "applovin.com",
        "applvn.com",
        "vungle.com",
        "ironsrc.com",
        "inmobi.com",
        "chartboost.com",
        "adjust.com",
        "appsflyer.com",
        "taboola.com",
        "outbrain.com",
        "criteo.com",
        "criteo.net",
        "adnxs.com",
        "pubmatic.com",
        "rubiconproject.com",
        "openx.net",
        "casalemedia.com",
        "amazon-adsystem.com",
        "ads.tiktok.com",
        "analytics.tiktok.com",
        "ads.twitter.com",
        "ads-api.twitter.com",
        "ads.pinterest.com",
        "ads.reddit.com",
        "events.redditmedia.com",
        "scorecardresearch.com",
        "quantserve.com",
        "hotjar.com",
    )

    fun isAdBlockEnabled(): Boolean =
        runCatching { MmkvManager.decodeSettingsBool(PREF_ADBLOCK_ENABLED, false) }.getOrDefault(false)

    fun setAdBlockEnabled(enabled: Boolean) {
        MmkvManager.encodeSettings(PREF_ADBLOCK_ENABLED, enabled)
    }

    const val SVC_YOUTUBE = "youtube"
    const val SVC_DISCORD = "discord"
    const val SVC_INSTAGRAM = "instagram"
    const val SVC_TWITTER = "twitter"
    const val SVC_TELEGRAM = "telegram"
    const val SVC_MUSIC = "music"
    const val SVC_VIDEO = "video"
    const val SVC_GAMES = "games"
    const val SVC_DEV = "dev"
    const val SVC_RU_BANKS = "ru_banks"

    val SERVICES: List<ServicePreset> = listOf(
        ServicePreset(
            SVC_YOUTUBE,
            listOf("youtube.com", "youtu.be", "googlevideo.com", "ytimg.com", "ggpht.com", "youtubei.googleapis.com"),
        ),
        ServicePreset(
            SVC_DISCORD,
            listOf("discord.com", "discord.gg", "discordapp.com", "discordapp.net", "discord.media", "discordcdn.com"),
        ),
        ServicePreset(
            SVC_INSTAGRAM,
            listOf("instagram.com", "cdninstagram.com", "facebook.com", "fbcdn.net", "threads.net"),
        ),
        ServicePreset(
            SVC_TWITTER,
            listOf("x.com", "twitter.com", "twimg.com", "t.co"),
        ),
        ServicePreset(
            SVC_TELEGRAM,
            listOf("telegram.org", "t.me", "telegram.me", "tdesktop.com"),
        ),
        ServicePreset(
            SVC_MUSIC,
            listOf("spotify.com", "scdn.co", "soundcloud.com", "sndcdn.com"),
        ),
        ServicePreset(
            SVC_VIDEO,
            listOf("netflix.com", "nflxvideo.net", "twitch.tv", "ttvnw.net", "vimeo.com"),
        ),
        ServicePreset(
            SVC_GAMES,
            listOf("steampowered.com", "steamcommunity.com", "epicgames.com", "roblox.com", "supercell.com"),
        ),
        ServicePreset(
            SVC_DEV,
            listOf("github.com", "githubusercontent.com", "docker.io", "npmjs.org", "pypi.org"),
        ),
        ServicePreset(
            SVC_RU_BANKS,
            listOf("sberbank.ru", "tbank.ru", "alfabank.ru", "vtb.ru", "gosuslugi.ru", "nalog.gov.ru", "mos.ru", "ozon.ru", "wildberries.ru"),
        ),
    )

    private val DOMAIN_LABEL = Regex("^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$")
    private val IPV4_PATTERN = Regex("^\\d{1,3}(\\.\\d{1,3}){3}$")

    /**
     * Normalizes user input (`https://Sub.Example.com:443/path`, `*.example.com`, Cyrillic IDN)
     * into a safe ASCII domain name, or returns null if invalid.
     */
    fun normalizeDomain(raw: String): String? {
        var s = raw.trim()
        if (s.isEmpty() || s.any { it == '\r' || it == '\n' || it == '\u0000' || it.isWhitespace() }) {
            return null
        }
        val schemeIdx = s.indexOf("://")
        if (schemeIdx >= 0) {
            s = s.substring(schemeIdx + 3)
        }
        s = s.substringBefore('/').substringBefore('?').substringBefore('#')
        s = s.substringAfterLast('@')
        s = s.substringBefore(':')
        while (s.startsWith("*.")) s = s.removePrefix("*.")
        s = s.trim('.')
        if (s.isEmpty() || s.length > 253) return null

        val ascii = try {
            IDN.toASCII(s, IDN.ALLOW_UNASSIGNED).lowercase(Locale.US)
        } catch (_: Exception) {
            return null
        }
        if (ascii.length > 253 || IPV4_PATTERN.matches(ascii)) return null
        val labels = ascii.split('.')
        if (labels.size < 2) return null
        if (labels.any { !DOMAIN_LABEL.matches(it) }) return null
        if (labels.last().all { it.isDigit() }) return null
        return ascii
    }

    fun serviceOverrides(): Map<String, SiteAction> {
        val raw = MmkvManager.decodeSettingsString(PREF_SERVICE_OVERRIDES) ?: return emptyMap()
        val map = linkedMapOf<String, SiteAction>()
        raw.split(';').forEach { entry ->
            val parts = entry.split('=', limit = 2)
            if (parts.size == 2) {
                val action = SiteAction.fromKey(parts[1])
                if (action != SiteAction.DEFAULT) {
                    map[parts[0]] = action
                }
            }
        }
        return map
    }

    fun setServiceOverride(serviceId: String, action: SiteAction) {
        val updated = serviceOverrides().toMutableMap()
        if (action == SiteAction.DEFAULT) {
            updated.remove(serviceId)
        } else {
            updated[serviceId] = action
        }
        val encoded = updated.entries.joinToString(";") { "${it.key}=${it.value.key}" }
        MmkvManager.encodeSettings(PREF_SERVICE_OVERRIDES, encoded)
    }

    fun customRules(): List<CustomSiteRule> {
        val raw = MmkvManager.decodeSettingsString(PREF_CUSTOM_RULES) ?: return emptyList()
        return JsonUtil.fromJsonSafe(raw, Array<CustomSiteRule>::class.java)?.toList().orEmpty()
    }

    fun saveCustomRules(rules: List<CustomSiteRule>) {
        MmkvManager.encodeSettings(PREF_CUSTOM_RULES, JsonUtil.toJson(rules))
    }

    fun addOrUpdateCustomRule(rawDomain: String, action: SiteAction): Boolean {
        val normalized = normalizeDomain(rawDomain) ?: return false
        if (action == SiteAction.DEFAULT) return false
        val current = customRules().filterNot { it.domain.equals(normalized, ignoreCase = true) }
        saveCustomRules(listOf(CustomSiteRule(normalized, action.key)) + current)
        return true
    }

    fun removeCustomRule(domain: String) {
        val updated = customRules().filterNot { it.domain.equals(domain, ignoreCase = true) }
        saveCustomRules(updated)
    }

    fun activeRuleCount(): Int = serviceOverrides().size + customRules().size

    fun needsByeDpi(
        overrides: Map<String, SiteAction> = serviceOverrides(),
        custom: List<CustomSiteRule> = customRules(),
    ): Boolean {
        if (overrides.values.any { it == SiteAction.BYEDPI }) return true
        return custom.any { SiteAction.fromKey(it.action) == SiteAction.BYEDPI }
    }

    /**
     * Compiles service and custom rules into Xray routing rules grouped by outbound tag.
     * Custom domains appear before service presets so explicit user domains win on overlap.
     */
    fun toXrayRules(
        overrides: Map<String, SiteAction> = serviceOverrides(),
        custom: List<CustomSiteRule> = customRules(),
        byeDpiAvailable: Boolean = false,
        adBlockEnabled: Boolean = isAdBlockEnabled(),
    ): List<V2rayConfig.RoutingBean.RulesBean> {
        val result = mutableListOf<V2rayConfig.RoutingBean.RulesBean>()

        fun appendGrouped(pairs: List<Pair<String, SiteAction>>) {
            val grouped = linkedMapOf<String, LinkedHashSet<String>>()
            for ((domain, action) in pairs) {
                val tag = resolveOutboundTag(action, byeDpiAvailable) ?: continue
                grouped.getOrPut(tag) { linkedSetOf() }.add("domain:$domain")
            }
            for ((tag, domains) in grouped) {
                if (domains.isNotEmpty()) {
                    result.add(
                        V2rayConfig.RoutingBean.RulesBean(
                            domain = ArrayList(domains),
                            outboundTag = tag,
                        )
                    )
                }
            }
        }

        // Custom domain rules first (highest priority).
        val customPairs = custom.mapNotNull { rule ->
            val dom = normalizeDomain(rule.domain) ?: return@mapNotNull null
            val act = SiteAction.fromKey(rule.action)
            if (act == SiteAction.DEFAULT) null else dom to act
        }
        appendGrouped(customPairs)

        // Built-in service presets next.
        val servicePairs = mutableListOf<Pair<String, SiteAction>>()
        for (svc in SERVICES) {
            val act = overrides[svc.id] ?: continue
            if (act == SiteAction.DEFAULT) continue
            for (d in svc.domains) {
                servicePairs.add(d to act)
            }
        }
        appendGrouped(servicePairs)

        if (adBlockEnabled) {
            result.add(
                V2rayConfig.RoutingBean.RulesBean(
                    domain = ArrayList(ADBLOCK_DOMAINS.map { "domain:$it" }),
                    outboundTag = AppConfig.TAG_BLOCKED,
                )
            )
        }
        return result
    }

    /**
     * Exports DNS routing rules matching [toXrayRules] so DIRECT sites resolve with domestic DNS
     * and VPN/ByeDPI sites resolve with remote DoH.
     */
    fun toDnsDomainRules(
        overrides: Map<String, SiteAction> = serviceOverrides(),
        custom: List<CustomSiteRule> = customRules(),
        adBlockEnabled: Boolean = isAdBlockEnabled(),
    ): List<CoreConfigContext.RoutingDomainRule> {
        return toXrayRules(overrides, custom, byeDpiAvailable = true, adBlockEnabled = adBlockEnabled).mapNotNull { rule ->
            val domains = rule.domain?.takeIf { it.isNotEmpty() } ?: return@mapNotNull null
            val normalizedTag = when (rule.outboundTag) {
                AppConfig.TAG_DIRECT -> AppConfig.TAG_DIRECT
                AppConfig.TAG_BLOCKED -> AppConfig.TAG_BLOCKED
                else -> AppConfig.TAG_PROXY
            }
            CoreConfigContext.RoutingDomainRule(domain = domains, outboundTag = normalizedTag)
        }
    }

    internal fun resolveOutboundTag(action: SiteAction, byeDpiAvailable: Boolean): String? = when (action) {
        SiteAction.DEFAULT -> null
        SiteAction.VPN -> AppConfig.TAG_PROXY
        SiteAction.BYEDPI -> if (byeDpiAvailable) AppConfig.TAG_BYEDPI else AppConfig.TAG_PROXY
        SiteAction.DIRECT -> AppConfig.TAG_DIRECT
        SiteAction.BLOCK -> AppConfig.TAG_BLOCKED
    }
}