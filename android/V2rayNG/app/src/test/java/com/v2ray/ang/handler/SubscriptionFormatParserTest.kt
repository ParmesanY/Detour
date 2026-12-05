package com.v2ray.ang.handler

import com.v2ray.ang.AppConfig
import com.v2ray.ang.detour.FailoverPicker
import com.v2ray.ang.detour.QuickRules
import com.v2ray.ang.enums.EConfigType
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertNotNull
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test

class SubscriptionFormatParserTest {

    @Test
    fun `parses Clash YAML block and inline proxies`() {
        val yaml = """
            port: 7890
            proxies:
              - name: "DE Reality"
                type: vless
                server: 1.2.3.4
                port: 443
                uuid: 11111111-1111-1111-1111-111111111111
                tls: true
                servername: yandex.ru
                flow: xtls-rprx-vision
                client-fingerprint: chrome
                reality-opts:
                  public-key: pubkey123
                  short-id: abcd
              - {name: "NL WS", type: vless, server: nl.example.com, port: 443, uuid: 22222222-2222-2222-2222-222222222222, tls: true, network: ws, ws-opts: {path: /ws, headers: {Host: cdn.example.com}}}
              - name: "FI Hy2"
                type: hysteria2
                server: fi.example.com
                port: 8443
                password: secret
                sni: fi.example.com
                skip-cert-verify: true
            proxy-groups:
              - name: Auto
        """.trimIndent()

        val items = SubscriptionFormatParser.parse(yaml)
        assertEquals(3, items.size)

        val de = items[0]
        assertEquals(EConfigType.VLESS, de.configType)
        assertEquals("DE Reality", de.remarks)
        assertEquals(AppConfig.REALITY, de.security)
        assertEquals("yandex.ru", de.sni)
        assertEquals("pubkey123", de.publicKey)
        assertEquals("abcd", de.shortId)

        val nl = items[1]
        assertEquals("NL WS", nl.remarks)
        assertEquals("ws", nl.network)
        assertEquals("/ws", nl.path)
        assertEquals("cdn.example.com", nl.host)

        val fi = items[2]
        assertEquals(EConfigType.HYSTERIA2, fi.configType)
        assertEquals("secret", fi.password)
        assertEquals(true, fi.insecure)
    }

    @Test
    fun `parses sing-box JSON outbounds skipping direct and selector`() {
        val json = """
            {
              "outbounds": [
                {"type": "direct", "tag": "direct"},
                {"type": "selector", "tag": "proxy", "outbounds": ["DE VLESS"]},
                {
                  "type": "vless",
                  "tag": "DE VLESS",
                  "server": "de.example.com",
                  "server_port": 443,
                  "uuid": "33333333-3333-3333-3333-333333333333",
                  "flow": "xtls-rprx-vision",
                  "tls": {
                    "enabled": true,
                    "server_name": "vk.com",
                    "utls": {"enabled": true, "fingerprint": "chrome"},
                    "reality": {"enabled": true, "public_key": "pk99", "short_id": "01"}
                  }
                },
                {
                  "type": "trojan",
                  "tag": "SE Trojan",
                  "server": "se.example.com",
                  "server_port": 443,
                  "password": "pw",
                  "tls": {"enabled": true, "server_name": "se.example.com"},
                  "transport": {"type": "ws", "path": "/t", "headers": {"Host": "cdn.se.example.com"}}
                }
              ]
            }
        """.trimIndent()

        val items = SubscriptionFormatParser.parse(json)
        assertEquals(2, items.size)
        assertEquals("DE VLESS", items[0].remarks)
        assertEquals(AppConfig.REALITY, items[0].security)
        assertEquals("vk.com", items[0].sni)
        assertEquals("SE Trojan", items[1].remarks)
        assertEquals("ws", items[1].network)
        assertEquals("/t", items[1].path)
    }

    @Test
    fun `SubscriptionInfoParser parses Profile-Update-Interval and Announce headers`() {
        val info = SubscriptionInfoParser.parse(
            userInfo = "upload=10; download=20; total=100; expire=1800000000",
            profileTitle = "MyVPN",
            supportUrl = "https://t.me/myvpn",
            webPageUrl = null,
            updateInterval = "12",
            announce = "Maintenance tonight at 03:00",
            announceUrl = "https://t.me/myvpn_news",
        )
        assertNotNull(info)
        assertEquals(12, info!!.updateIntervalHours)
        assertEquals("Maintenance tonight at 03:00", info.announce)
        assertEquals("https://t.me/myvpn_news", info.announceUrl)
    }

    @Test
    fun `FailoverPicker prioritizes whitelist-friendly servers when RU whitelist is active`() {
        assertTrue(FailoverPicker.isWhitelistFriendly("1.2.3.4", null, "yandex.ru", "tcp", "reality"))
        assertTrue(FailoverPicker.isWhitelistFriendly("1.2.3.4", null, "example.com", "xhttp", "tls"))
        assertFalse(FailoverPicker.isWhitelistFriendly("1.2.3.4", null, "example.com", "tcp", "tls"))

        val candidates = listOf(
            FailoverPicker.Candidate("cur", 500, 0, whitelistFriendly = false),
            FailoverPicker.Candidate("fast-plain", 30, 1, whitelistFriendly = false),
            FailoverPicker.Candidate("ru-sni", 80, 2, whitelistFriendly = true),
        )
        assertEquals("fast-plain", FailoverPicker.pickNext(candidates, "cur", emptySet(), preferWhitelist = false))
        assertEquals("ru-sni", FailoverPicker.pickNext(candidates, "cur", emptySet(), preferWhitelist = true))
    }

    @Test
    fun `QuickRules adblock toggle emits blocked domain rule`() {
        val without = QuickRules.toXrayRules(emptyMap(), emptyList(), byeDpiAvailable = false, adBlockEnabled = false)
        assertTrue(without.isEmpty())
        val with = QuickRules.toXrayRules(emptyMap(), emptyList(), byeDpiAvailable = false, adBlockEnabled = true)
        assertEquals(1, with.size)
        assertEquals(AppConfig.TAG_BLOCKED, with[0].outboundTag)
        assertTrue(with[0].domain!!.contains("domain:doubleclick.net"))
    }

    @Test
    fun `UpdateCheckerManager extracts release tag from GitHub web redirect`() {
        assertEquals(
            "v0.7.0",
            UpdateCheckerManager.extractTagFromRedirectLocation("https://github.com/ParmesanY/Detour/releases/tag/v0.7.0"),
        )
        assertEquals(
            "android-v0.6.9",
            UpdateCheckerManager.extractTagFromRedirectLocation("/ParmesanY/Detour/releases/tag/android-v0.6.9?foo=1"),
        )
    }
}