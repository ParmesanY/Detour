package com.v2ray.ang.detour

import com.v2ray.ang.enums.EConfigType
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test

class FailoverPickerTest {

    @Test
    fun extractCountry_readsLastFlagOrCode() {
        assertEquals("DE", FailoverPicker.extractCountry("🇩🇪 Frankfurt #1"))
        // Relay "RU -> FI": exit country is Finland (last flag).
        assertEquals("FI", FailoverPicker.extractCountry("🇷🇺→🇫🇮 Helsinki"))
        assertEquals("NL", FailoverPicker.extractCountry("[NL] Amsterdam"))
        assertNull(FailoverPicker.extractCountry("My Server"))
    }

    @Test
    fun pickNext_prefersSameHostThenSameCountryThenPriorThenDelay() {
        val list = listOf(
            FailoverPicker.Candidate("cur", 50, 0, country = "DE", sameHost = true, transportPrior = 0.60),
            FailoverPicker.Candidate("same-host-xhttp", 90, 1, country = "DE", sameHost = true, transportPrior = 0.74),
            FailoverPicker.Candidate("same-country-fast", 30, 2, country = "DE", sameHost = false, transportPrior = 0.74),
            FailoverPicker.Candidate("other-country", 10, 3, country = "NL", sameHost = false, transportPrior = 0.74),
        )

        assertEquals("same-host-xhttp", FailoverPicker.pickNext(list, "cur", emptySet(), "DE"))
        assertEquals("same-country-fast", FailoverPicker.pickNext(list, "cur", setOf("same-host-xhttp"), "DE"))
        assertEquals("other-country", FailoverPicker.pickNext(list, "cur", setOf("same-host-xhttp", "same-country-fast"), "DE"))
        assertNull(FailoverPicker.pickNext(list, "cur", setOf("same-host-xhttp", "same-country-fast", "other-country"), "DE"))
    }

    @Test
    fun pickNext_prefersUdpBackupOnTcpFreeze() {
        val list = listOf(
            FailoverPicker.Candidate("cur", 40, 0, country = "DE", sameHost = true, transportPrior = 0.60, isUdp = false),
            FailoverPicker.Candidate("xhttp", 45, 1, country = "DE", sameHost = true, transportPrior = 0.74, isUdp = false),
            FailoverPicker.Candidate("hy2", 65, 2, country = "DE", sameHost = true, transportPrior = 0.55, isUdp = true),
        )

        assertEquals("xhttp", FailoverPicker.pickNext(list, "cur", emptySet(), "DE", preferUdp = false))
        assertEquals("hy2", FailoverPicker.pickNext(list, "cur", emptySet(), "DE", preferUdp = true))
    }

    @Test
    fun pickNext_ordersKnownPingBeforeUntestedBeforeFailed() {
        val list = listOf(
            FailoverPicker.Candidate("cur", 50, 0, country = "FI"),
            FailoverPicker.Candidate("failed", -1, 1, country = "FI"),
            FailoverPicker.Candidate("untested", 0, 2, country = "FI"),
            FailoverPicker.Candidate("slow", 220, 3, country = "FI"),
            FailoverPicker.Candidate("fast", 80, 4, country = "FI"),
        )

        assertEquals("fast", FailoverPicker.pickNext(list, "cur", emptySet(), "FI"))
        assertEquals("untested", FailoverPicker.pickNext(list, "cur", setOf("fast", "slow"), "FI"))
        assertEquals("failed", FailoverPicker.pickNext(list, "cur", setOf("fast", "slow", "untested"), "FI"))
    }

    @Test
    fun transportPrior_and_isUdp_matchExpectedHierarchy() {
        assertTrue(FailoverPicker.transportPrior(EConfigType.VLESS, "xhttp", "reality") > FailoverPicker.transportPrior(EConfigType.VLESS, "tcp", "reality"))
        assertTrue(FailoverPicker.isUdp(EConfigType.HYSTERIA2))
        assertTrue(FailoverPicker.isUdp(EConfigType.WIREGUARD))
        assertFalse(FailoverPicker.isUdp(EConfigType.VLESS))
        assertFalse(FailoverPicker.isUdp(EConfigType.TROJAN))
    }

    @Test
    fun pickFastestChoosesLowestPositivePingAndBreaksTiesByPrior() {
        val candidates = listOf(
            FailoverPicker.Candidate("dead", delayMillis = -1, order = 0, transportPrior = 0.74),
            FailoverPicker.Candidate("untested", delayMillis = 0, order = 1, transportPrior = 0.74),
            FailoverPicker.Candidate("slow", delayMillis = 180, order = 2, transportPrior = 0.74),
            FailoverPicker.Candidate("fast_low_prior", delayMillis = 45, order = 3, transportPrior = 0.54),
            FailoverPicker.Candidate("fast_high_prior", delayMillis = 45, order = 4, transportPrior = 0.74),
        )
        val best = FailoverPicker.pickFastest(candidates)
        assertEquals("fast_high_prior", best?.guid)
        assertEquals(null, FailoverPicker.pickFastest(candidates.take(2)))
    }
}