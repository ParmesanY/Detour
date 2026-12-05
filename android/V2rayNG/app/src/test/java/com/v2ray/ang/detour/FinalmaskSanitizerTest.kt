package com.v2ray.ang.detour

import com.google.gson.JsonParser
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertNotNull
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test

class FinalmaskSanitizerTest {

    @Test
    fun fixesRealityTlsHelloAndLegacyInterval() {
        val fm = JsonParser.parseString(
            """{"tcp":[{"type":"fragment","settings":{"length":"10-20","packets":"tlshello","interval":"10-20"}}]}"""
        ).asJsonObject

        val result = FinalmaskSanitizer.applyToFinalMask(
            existing = fm,
            security = "reality",
            isWireGuard = false,
            mode = FinalmaskSanitizer.MODE_AUTO,
            wgNoise = false,
        )

        assertNotNull(result)
        assertTrue(FinalmaskSanitizer.hasTcpFragment(result))
        val settings = result!!.getAsJsonArray("tcp")[0].asJsonObject.getAsJsonObject("settings")
        assertEquals("1-3", settings.get("packets").asString)
        assertEquals("10-20", settings.get("delay").asString)
        assertFalse(settings.has("interval"))
    }

    @Test
    fun keepsTlsHelloOnPlainTlsWhileFixingInterval() {
        val fm = JsonParser.parseString(
            """{"tcp":[{"type":"fragment","settings":{"length":"10-20","packets":"tlshello","interval":"5-10"}}]}"""
        ).asJsonObject

        val result = FinalmaskSanitizer.applyToFinalMask(
            existing = fm,
            security = "tls",
            isWireGuard = false,
            mode = FinalmaskSanitizer.MODE_AUTO,
            wgNoise = false,
        )

        val settings = result!!.getAsJsonArray("tcp")[0].asJsonObject.getAsJsonObject("settings")
        assertEquals("tlshello", settings.get("packets").asString)
        assertEquals("5-10", settings.get("delay").asString)
        assertFalse(settings.has("interval"))
    }

    @Test
    fun stripRemovesFragmentButPreservesHysteriaQuicParams() {
        val fm = JsonParser.parseString(
            """{"quicParams":{"congestion":"bbr"},"tcp":[{"type":"fragment","settings":{"packets":"1-3"}}]}"""
        ).asJsonObject

        val result = FinalmaskSanitizer.applyToFinalMask(
            existing = fm,
            security = "tls",
            isWireGuard = false,
            mode = FinalmaskSanitizer.MODE_STRIP,
            wgNoise = false,
        )

        assertNotNull(result)
        assertFalse(FinalmaskSanitizer.hasTcpFragment(result))
        assertTrue(result!!.has("quicParams"))
    }

    @Test
    fun stripReturnsNullWhenOnlyTcpFragmentPresent() {
        val fm = JsonParser.parseString(
            """{"tcp":[{"type":"fragment","settings":{"packets":"1-3"}}]}"""
        ).asJsonObject

        val result = FinalmaskSanitizer.applyToFinalMask(
            existing = fm,
            security = "reality",
            isWireGuard = false,
            mode = FinalmaskSanitizer.MODE_STRIP,
            wgNoise = false,
        )

        assertNull(result)
    }

    @Test
    fun addsWireGuardUdpNoiseWhenEnabled() {
        val result = FinalmaskSanitizer.applyToFinalMask(
            existing = null,
            security = null,
            isWireGuard = true,
            mode = FinalmaskSanitizer.MODE_AUTO,
            wgNoise = true,
        )

        assertNotNull(result)
        assertTrue(FinalmaskSanitizer.hasUdpNoise(result))
        val noiseArr = result!!.getAsJsonArray("udp")[0].asJsonObject
            .getAsJsonObject("settings").getAsJsonArray("noise")
        assertEquals(4, noiseArr.size())
    }

    @Test
    fun sanitizesCustomBalancerXrayConfigOutbounds() {
        val custom = JsonParser.parseString(
            """
            {
              "outbounds": [
                {
                  "tag": "proxy-1",
                  "protocol": "vless",
                  "streamSettings": {
                    "network": "tcp",
                    "security": "reality",
                    "finalmask": {
                      "tcp": [{"type": "fragment", "settings": {"length": "10-20", "packets": "tlshello", "interval": "10-20"}}]
                    }
                  }
                },
                { "tag": "direct", "protocol": "freedom" }
              ]
            }
            """.trimIndent()
        ).asJsonObject

        val changed = FinalmaskSanitizer.applyToCustomConfig(
            root = custom,
            mode = FinalmaskSanitizer.MODE_AUTO,
            wgNoise = false,
        )

        assertTrue(changed)
        val settings = custom.getAsJsonArray("outbounds")[0].asJsonObject
            .getAsJsonObject("streamSettings")
            .getAsJsonObject("finalmask")
            .getAsJsonArray("tcp")[0].asJsonObject
            .getAsJsonObject("settings")
        assertEquals("1-3", settings.get("packets").asString)
        assertEquals("10-20", settings.get("delay").asString)
        assertFalse(settings.has("interval"))
    }
}