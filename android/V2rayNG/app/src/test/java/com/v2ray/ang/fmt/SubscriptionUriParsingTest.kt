package com.v2ray.ang.fmt

import com.v2ray.ang.util.Utils
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertNotNull
import org.junit.jupiter.api.Test

class SubscriptionUriParsingTest {

    @Test
    fun `VlessFmt parses provider URIs with brackets percent pipes and trailing ampersand`() {
        val uri = "vless://11111111-2222-3333-4444-555555555555@de.example.com:443?type=tcp&security=reality&pbk=abc123&fp=chrome&sni=example.com&sid=01&&flow=xtls-rprx-vision&#Germany [VLESS] | 100% Fast"
        val profile = VlessFmt.parse(uri)
        assertNotNull(profile)
        assertEquals("de.example.com", profile!!.server)
        assertEquals("443", profile.serverPort)
        assertEquals("xtls-rprx-vision", profile.flow)
        assertEquals("Germany [VLESS] | 100% Fast", profile.remarks)
    }

    @Test
    fun `VlessFmt preserves equals signs in ws early-data path and xhttp json extra`() {
        val wsUri = "vless://11111111-2222-3333-4444-555555555555@nl.example.com:443?encryption=none&security=tls&type=ws&path=/ws?ed=2048&host=cdn.example.com#NL [WS]"
        val wsProfile = VlessFmt.parse(wsUri)
        assertNotNull(wsProfile)
        assertEquals("/ws?ed=2048", wsProfile!!.path)

        val xhttpUri = "vless://11111111-2222-3333-4444-555555555555@fi.example.com:443?encryption=none&security=reality&type=xhttp&mode=auto&extra={\"xPaddingBytes\":\"100-200\"}#FI [XHTTP]"
        val xhttpProfile = VlessFmt.parse(xhttpUri)
        assertNotNull(xhttpProfile)
        assertEquals("{\"xPaddingBytes\":\"100-200\"}", xhttpProfile!!.xhttpExtra)
    }

    @Test
    fun `fixIllegalUrl preserves IPv6 host brackets while escaping fragment brackets`() {
        val raw = "vless://uuid@[2001:db8::1]:443?type=tcp&security=none#IPv6 [Node]"
        val fixed = Utils.fixIllegalUrl(raw)
        assertEquals("vless://uuid@[2001:db8::1]:443?type=tcp&security=none#IPv6%20%5BNode%5D", fixed)
        val profile = VlessFmt.parse(raw)
        assertNotNull(profile)
        assertEquals("2001:db8::1", profile!!.server)
    }
}