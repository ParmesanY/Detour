package com.v2ray.ang.detour

import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertNotNull
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test

class IncyLinkDecoderTest {

    // Official cross-platform pinned test vector from MIT @incy/link-encoder
    private val pinnedVector =
        "incy://crypt1/AAECAwQFBgcICQoLNyIQL3rDwRZqnyoD8pGKSLXP6o8NdSXQVSSALNbbUyIr__tWGFUexdIfKvvmDnuDGbmBvuppfNef6aKNZUwOm4c-Sg"

    @Test
    fun `decodes official pinned crypt1 vector`() {
        assertTrue(IncyLinkDecoder.isCrypt1Link(pinnedVector))
        val decoded = IncyLinkDecoder.decode(pinnedVector)
        assertNotNull(decoded)
        assertEquals("https://sub.example.com/test-vector", decoded!!.url)
        assertNull(decoded.name)
    }

    @Test
    fun `ProviderLinks unwraps incy crypt1 and detects clipboard candidate`() {
        assertEquals(
            "https://sub.example.com/test-vector",
            ProviderLinks.extractImportPayload(pinnedVector),
        )
        val clip = ProviderLinks.detectClipboardCandidate(pinnedVector)
        assertNotNull(clip)
        assertEquals(ProviderLinks.CandidateKind.SUBSCRIPTION_LINK, clip!!.kind)
        assertTrue(clip.preview.startsWith("incy"))
    }

    @Test
    fun `rejects tampered or non-crypt1 links`() {
        assertFalse(IncyLinkDecoder.isCrypt1Link("incy://add/https://example.com"))
        assertNull(IncyLinkDecoder.decode("incy://add/https://example.com"))
        val tampered = pinnedVector.dropLast(4) + "AAAA"
        assertNull(IncyLinkDecoder.decode(tampered))
    }
}