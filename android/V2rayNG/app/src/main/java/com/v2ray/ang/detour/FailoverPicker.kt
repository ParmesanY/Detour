package com.v2ray.ang.detour

import com.v2ray.ang.enums.EConfigType

/**
 * Pure server selection logic for Android auto-failover (mirrors desktop Detour 0.4.0–0.5.11):
 * 1. Same machine over another transport first (keeps IP, escapes a single blocked transport).
 * 2. Same exit country next.
 * 3. After a TCP freeze, prefer a UDP backup (Hysteria2 / WireGuard) unless UDP failed recently.
 * 4. Higher public Russian-ISP survival prior among otherwise equal servers.
 * 5. Known working delay (> 0) by lowest ping, then untested (0) in list order, failed (< 0) last.
 */
object FailoverPicker {

    data class Candidate(
        val guid: String,
        val delayMillis: Long,
        val order: Int,
        val country: String? = null,
        val sameHost: Boolean = false,
        val transportPrior: Double = 0.52,
        val isUdp: Boolean = false,
        val whitelistFriendly: Boolean = false,
    )

    private val CODE_TAG = Regex("""(?:^|[\s\[(|_-])([A-Z]{2})(?:$|[\s\])|_-])""")

    private val RU_WHITELIST_KEYWORDS = listOf(
        "yandex", "ya.ru", "vk.com", "vk.ru", "gosuslugi", "sber", "ozon",
        "wildberries", "wb.ru", "max.ru", "avito", "tbank", "tinkoff",
        "mail.ru", "dzen", "rutube", "kinopoisk", "2gis", "mts.ru",
        "megafon", "beeline", "tele2", "alfabank", "vtb.ru", "nalog.gov.ru",
    )

    /**
     * Heuristic: returns true when a server uses an RU-whitelist SNI/host (`.ru`/`.su`/`.xn--p1ai`
     * or known Russian portal) or XHTTP/SplitHTTP transport commonly deployed behind whitelist relays.
     */
    fun isWhitelistFriendly(
        server: String?,
        host: String?,
        sni: String?,
        network: String?,
        security: String?,
    ): Boolean {
        val net = network?.lowercase().orEmpty()
        val sec = security?.lowercase().orEmpty()
        if (net == "xhttp" || net == "splithttp") return true

        val names = listOfNotNull(sni, host, server)
            .map { it.trim().lowercase() }
            .filter { it.isNotEmpty() }
        if (names.any { n ->
                n.endsWith(".ru") || n.endsWith(".su") || n.endsWith(".xn--p1ai") ||
                    RU_WHITELIST_KEYWORDS.any { kw -> n.contains(kw) }
            }
        ) {
            return true
        }
        return sec == "reality" && (net == "grpc" || net == "ws")
    }

    fun isUdp(configType: EConfigType): Boolean =
        configType == EConfigType.HYSTERIA2 ||
            configType == EConfigType.HYSTERIA ||
            configType == EConfigType.WIREGUARD

    /**
     * Survival priors on Russian ISPs when no live telemetry is present (same order as desktop 0.5.8).
     */
    fun transportPrior(configType: EConfigType, network: String?, security: String?): Double {
        val net = network?.lowercase().orEmpty()
        val sec = security?.lowercase().orEmpty()
        return when (configType) {
            EConfigType.VLESS -> when {
                sec == "reality" && (net == "xhttp" || net == "splithttp") -> 0.74
                net == "xhttp" || net == "splithttp" -> 0.72
                net == "ws" -> 0.70
                net == "grpc" -> 0.62
                sec == "reality" -> 0.60
                sec == "tls" -> 0.58
                else -> 0.54
            }
            EConfigType.TROJAN -> 0.58
            EConfigType.WIREGUARD -> 0.58
            EConfigType.HYSTERIA2, EConfigType.HYSTERIA -> 0.55
            else -> 0.52
        }
    }

    /**
     * Extracts the exit country's 2-letter ISO code from server remarks: takes the LAST flag emoji
     * (so a Russian relay like "🇷🇺→🇩🇪 Berlin" returns "DE"), or falls back to a standalone 2-letter code.
     */
    fun extractCountry(remarks: String?): String? {
        if (remarks.isNullOrBlank()) return null
        val flags = mutableListOf<String>()
        var i = 0
        while (i < remarks.length) {
            val cp1 = remarks.codePointAt(i)
            val step1 = Character.charCount(cp1)
            if (cp1 in 0x1F1E6..0x1F1FF && i + step1 < remarks.length) {
                val cp2 = remarks.codePointAt(i + step1)
                if (cp2 in 0x1F1E6..0x1F1FF) {
                    val c1 = ('A'.code + (cp1 - 0x1F1E6)).toChar()
                    val c2 = ('A'.code + (cp2 - 0x1F1E6)).toChar()
                    flags.add("$c1$c2")
                    i += step1 + Character.charCount(cp2)
                    continue
                }
            }
            i += step1
        }
        if (flags.isNotEmpty()) return flags.last()
        return CODE_TAG.findAll(remarks).lastOrNull()?.groupValues?.getOrNull(1)
    }

    fun pickNext(
        candidates: List<Candidate>,
        currentGuid: String,
        recentlyTried: Set<String>,
        currentCountry: String? = null,
        preferUdp: Boolean = false,
        preferWhitelist: Boolean = false,
    ): String? {
        return candidates
            .asSequence()
            .filter { it.guid != currentGuid && it.guid !in recentlyTried }
            .sortedWith(
                compareBy<Candidate>(
                    { if (preferWhitelist) (if (it.whitelistFriendly) 0 else 1) else 0 },
                    { if (it.sameHost) 0 else 1 },
                    { if (currentCountry != null && it.country == currentCountry) 0 else 1 },
                    { if (preferUdp && it.isUdp) 0 else 1 },
                    { -it.transportPrior },
                    {
                        when {
                            it.delayMillis > 0L -> 0
                            it.delayMillis == 0L -> 1
                            else -> 2
                        }
                    },
                    { if (it.delayMillis > 0L) it.delayMillis else 0L },
                    { it.order },
                )
            )
            .firstOrNull()
            ?.guid
    }

    /**
     * Picks the lowest-latency working server (delayMillis > 0), breaking ties by higher Russian-ISP
     * transport survival prior and original subscription order.
     */
    fun pickFastest(candidates: List<Candidate>): Candidate? {
        return candidates
            .asSequence()
            .filter { it.delayMillis > 0L }
            .sortedWith(
                compareBy<Candidate>(
                    { it.delayMillis },
                    { -it.transportPrior },
                    { it.order },
                )
            )
            .firstOrNull()
    }
}
