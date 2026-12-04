package com.v2ray.ang.detour

import com.v2ray.ang.AppConfig
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test

class QuickRulesTest {

    @Test
    fun normalizeDomainHandlesUrlsWildcardsAndRejectsInvalid() {
        assertEquals("example.com", QuickRules.normalizeDomain("https://Example.COM:443/path?a=1#frag"))
        assertEquals("sub.example.org", QuickRules.normalizeDomain("*.sub.example.org."))
        assertEquals("xn--d1acufc.xn--p1ai", QuickRules.normalizeDomain("https://домен.рф/test"))
        assertNull(QuickRules.normalizeDomain(""))
        assertNull(QuickRules.normalizeDomain("localhost"))
        assertNull(QuickRules.normalizeDomain("192.168.1.1"))
        assertNull(QuickRules.normalizeDomain("bad domain.com"))
        assertNull(QuickRules.normalizeDomain("evil.com\nnewline"))
        assertNull(QuickRules.normalizeDomain("-invalid.com"))
    }

    @Test
    fun toXrayRulesPrioritizesCustomRulesAndHandlesByeDpiFallback() {
        val overrides = mapOf(
            QuickRules.SVC_YOUTUBE to SiteAction.BYEDPI,
            QuickRules.SVC_RU_BANKS to SiteAction.DIRECT,
        )
        val custom = listOf(
            CustomSiteRule("custom.example.com", SiteAction.VPN.key),
            CustomSiteRule("ads.example.net", SiteAction.BLOCK.key),
        )

        assertTrue(QuickRules.needsByeDpi(overrides, custom))

        val withByeDpi = QuickRules.toXrayRules(overrides, custom, byeDpiAvailable = true)
        assertEquals(AppConfig.TAG_PROXY, withByeDpi[0].outboundTag)
        assertTrue(withByeDpi[0].domain!!.contains("domain:custom.example.com"))
        assertTrue(withByeDpi.any { it.outboundTag == AppConfig.TAG_BLOCKED && it.domain!!.contains("domain:ads.example.net") })
        assertTrue(withByeDpi.any { it.outboundTag == AppConfig.TAG_BYEDPI && it.domain!!.contains("domain:youtube.com") })
        assertTrue(withByeDpi.any { it.outboundTag == AppConfig.TAG_DIRECT && it.domain!!.contains("domain:sberbank.ru") })

        // When ByeDPI binary is unavailable, BYEDPI rules fall back gracefully to proxy.
        val withoutByeDpi = QuickRules.toXrayRules(overrides, custom, byeDpiAvailable = false)
        assertFalse(withoutByeDpi.any { it.outboundTag == AppConfig.TAG_BYEDPI })
        assertTrue(withoutByeDpi.any { it.outboundTag == AppConfig.TAG_PROXY && it.domain!!.contains("domain:youtube.com") })
    }

    @Test
    fun toDnsDomainRulesMapsDirectAndProxyCleanly() {
        val overrides = mapOf(
            QuickRules.SVC_YOUTUBE to SiteAction.BYEDPI,
            QuickRules.SVC_RU_BANKS to SiteAction.DIRECT,
        )
        val dnsRules = QuickRules.toDnsDomainRules(overrides, emptyList())
        assertTrue(dnsRules.any { it.outboundTag == AppConfig.TAG_PROXY && it.domain.contains("domain:youtube.com") })
        assertTrue(dnsRules.any { it.outboundTag == AppConfig.TAG_DIRECT && it.domain.contains("domain:sberbank.ru") })
    }
}