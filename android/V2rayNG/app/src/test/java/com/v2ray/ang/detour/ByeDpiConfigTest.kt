package com.v2ray.ang.detour

import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertThrows
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test

class ByeDpiConfigTest {

    @Test
    fun sanitizeStripsBindPortAndDaemonFlags() {
        val cleaned = ByeDpiConfig.sanitizeExtraArgs(
            "--ip 0.0.0.0 -p 10808 --disorder 1 --port=8080 -i192.168.1.1 -p9090 -D --daemon --pidfile /tmp/a -P/tmp/b -E --transparent --tlsrec 1+s"
        )
        assertEquals(listOf("--disorder", "1", "--tlsrec", "1+s"), cleaned)
    }

    @Test
    fun sanitizeDropsControlCharactersAndPreservesQuotes() {
        val cleaned = ByeDpiConfig.sanitizeExtraArgs("--split 1 \"--mod-http=h,d\" --auto=torst")
        assertEquals(listOf("--split", "1", "--mod-http=h,d", "--auto=torst"), cleaned)

        val injected = ByeDpiConfig.sanitizeExtraArgs("--disorder\n1 --tlsrec 1+s")
        assertFalse(injected.any { it.contains('\n') || it.contains('\r') })
        assertTrue(injected.contains("--tlsrec"))
    }

    @Test
    fun buildCommandArgsAlwaysPinsLoopbackAndPort() {
        val cmd = ByeDpiConfig.buildCommandArgs(43210, "-i 0.0.0.0 --split 2 --auto=torst")
        assertEquals(listOf("--ip", "127.0.0.1", "--port", "43210", "--split", "2", "--auto=torst"), cmd)
    }

    @Test
    fun buildCommandArgsFallsBackToDefaultWhenSanitizedIsEmpty() {
        val cmd = ByeDpiConfig.buildCommandArgs(45123, "-i 0.0.0.0 -p 10808 -D")
        assertEquals("--ip", cmd[0])
        assertEquals("127.0.0.1", cmd[1])
        assertEquals("--port", cmd[2])
        assertEquals("45123", cmd[3])
        assertTrue(cmd.size > 4)
    }

    @Test
    fun buildCommandArgsRejectsInvalidPort() {
        assertThrows(IllegalArgumentException::class.java) {
            ByeDpiConfig.buildCommandArgs(0, "--disorder 1")
        }
        assertThrows(IllegalArgumentException::class.java) {
            ByeDpiConfig.buildCommandArgs(70000, "--disorder 1")
        }
    }

    @Test
    fun selectiveDomainsUseExplicitDomainRulesOnly() {
        assertTrue(ByeDpiConfig.SELECTIVE_DOMAINS.isNotEmpty())
        assertTrue(ByeDpiConfig.SELECTIVE_DOMAINS.all { it.startsWith("domain:") })
        assertTrue(ByeDpiConfig.SELECTIVE_DOMAINS.contains("domain:youtube.com"))
        assertTrue(ByeDpiConfig.SELECTIVE_DOMAINS.contains("domain:discord.com"))
    }

    @Test
    fun resolveStrategyArgsSwitchesBetweenWifiAndMobileWhenEnabled() {
        val wifiArgs = ByeDpiConfig.resolveStrategyArgs(
            perNetwork = true,
            kind = NetworkKind.WIFI,
            globalPresetId = ByeDpiConfig.PRESET_TLS_SOFT,
            globalCustom = "",
            wifiPresetId = ByeDpiConfig.PRESET_YT_DISCORD,
            wifiCustom = "",
            mobilePresetId = ByeDpiConfig.PRESET_MOBILE,
            mobileCustom = "",
        )
        val mobileArgs = ByeDpiConfig.resolveStrategyArgs(
            perNetwork = true,
            kind = NetworkKind.MOBILE,
            globalPresetId = ByeDpiConfig.PRESET_TLS_SOFT,
            globalCustom = "",
            wifiPresetId = ByeDpiConfig.PRESET_YT_DISCORD,
            wifiCustom = "",
            mobilePresetId = ByeDpiConfig.PRESET_MOBILE,
            mobileCustom = "",
        )
        val globalArgs = ByeDpiConfig.resolveStrategyArgs(
            perNetwork = false,
            kind = NetworkKind.MOBILE,
            globalPresetId = ByeDpiConfig.PRESET_TLS_SOFT,
            globalCustom = "",
            wifiPresetId = ByeDpiConfig.PRESET_YT_DISCORD,
            wifiCustom = "",
            mobilePresetId = ByeDpiConfig.PRESET_MOBILE,
            mobileCustom = "",
        )
        val customMobileArgs = ByeDpiConfig.resolveStrategyArgs(
            perNetwork = true,
            kind = NetworkKind.MOBILE,
            globalPresetId = ByeDpiConfig.PRESET_AUTO,
            globalCustom = "",
            wifiPresetId = ByeDpiConfig.PRESET_AUTO,
            wifiCustom = "",
            mobilePresetId = ByeDpiConfig.PRESET_CUSTOM,
            mobileCustom = "--oob 2 --tlsrec 1+s",
        )
        assertTrue(wifiArgs.contains("--mod-http=h,d"))
        assertTrue(mobileArgs.contains("--oob 1"))
        assertTrue(globalArgs.contains("--split 2"))
        assertEquals("--oob 2 --tlsrec 1+s", customMobileArgs)
    }
}