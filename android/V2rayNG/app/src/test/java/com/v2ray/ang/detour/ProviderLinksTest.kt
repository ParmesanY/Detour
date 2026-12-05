package com.v2ray.ang.detour

import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertNotNull
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Test

class ProviderLinksTest {

    @Test
    fun `extractImportPayload parses happ incy v2raytun hiddify and sing-box deep links`() {
        assertEquals(
            "https://sub.example.com/u/abc123",
            ProviderLinks.extractImportPayload("happ://add/https://sub.example.com/u/abc123")
        )
        assertEquals(
            "https://sub.example.com/u/abc123",
            ProviderLinks.extractImportPayload("v2raytun://import/https://sub.example.com/u/abc123")
        )
        assertEquals(
            "https://sub.example.com/u/abc123",
            ProviderLinks.extractImportPayload("incy://add/https://sub.example.com/u/abc123")
        )
        assertEquals(
            "https://sub.example.com/u/abc123",
            ProviderLinks.extractImportPayload("sing-box://import-remote-profile?url=https%3A%2F%2Fsub.example.com%2Fu%2Fabc123&name=MySub")
        )
    }

    @Test
    fun `extractImportPayload decodes sub base64 and direct url`() {
        // base64("https://sub.example.com/key") = aHR0cHM6Ly9zdWIuZXhhbXBsZS5jb20va2V5
        assertEquals(
            "https://sub.example.com/key",
            ProviderLinks.extractImportPayload("sub://aHR0cHM6Ly9zdWIuZXhhbXBsZS5jb20va2V5")
        )
        assertEquals(
            "https://sub.example.com/key",
            ProviderLinks.extractImportPayload("sub://https://sub.example.com/key")
        )
    }

    @Test
    fun `normalizeImportText rewrites deep-link lines and leaves plain configs intact`() {
        val raw = "happ://add/https://a.example/sub\nvless://uuid@1.2.3.4:443#NL"
        val out = ProviderLinks.normalizeImportText(raw)
        assertEquals("https://a.example/sub\nvless://uuid@1.2.3.4:443#NL", out)
    }

    @Test
    fun `detectClipboardCandidate accepts VPN links and rejects plain web URLs`() {
        assertNull(ProviderLinks.detectClipboardCandidate("https://www.gosuslugi.ru/"))
        assertNull(ProviderLinks.detectClipboardCandidate("hello world"))

        val sub = ProviderLinks.detectClipboardCandidate("v2raytun://import/https://panel.example.org/sub/42")
        assertNotNull(sub)
        assertEquals(ProviderLinks.CandidateKind.SUBSCRIPTION_LINK, sub!!.kind)
        assertEquals("https://panel.example.org/sub/42", sub.payload)

        val srv = ProviderLinks.detectClipboardCandidate("vless://1111@de.example.net:443?security=reality#Germany%201")
        assertNotNull(srv)
        assertEquals(ProviderLinks.CandidateKind.SERVER_CONFIG, srv!!.kind)
        assertEquals("VLESS · Germany 1", srv.preview)
    }
}