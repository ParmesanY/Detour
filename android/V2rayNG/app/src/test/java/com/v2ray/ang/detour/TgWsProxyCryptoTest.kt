package com.v2ray.ang.detour

import org.junit.jupiter.api.Assertions.assertArrayEquals
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertNotNull
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.security.MessageDigest
import java.security.SecureRandom

class TgWsProxyCryptoTest {

    @Test
    fun `parses valid MTProto obfuscated2 client handshake and extracts DC and media flag`() {
        val secretHex = "0123456789abcdef0123456789abcdef"
        val secretBytes = TgWsProxyCrypto.hexToBytes(secretHex)

        // Construct a synthetic Telegram client handshake for media DC2 (-2), padded intermediate (0xDDDDDDDD)
        val init = ByteArray(64) { (it * 7 + 3).toByte() }
        init[0] = 0x11
        val sha = MessageDigest.getInstance("SHA-256")
        sha.update(init, 8, 32)
        sha.update(secretBytes)
        val key = sha.digest()
        val iv = init.copyOfRange(40, 56)

        val tailPlain = byteArrayOf(
            0xDD.toByte(), 0xDD.toByte(), 0xDD.toByte(), 0xDD.toByte(),
            0xFE.toByte(), 0xFF.toByte(), // -2 LE i16 -> DC2 media
            0x42, 0x24,
        )
        val enc = TgWsProxyCrypto.AesCtrStream(key, iv)
        val encCopy = init.copyOf()
        enc.xorInPlace(encCopy)
        for (i in 0 until 8) {
            val ks = encCopy[56 + i].toInt() xor init[56 + i].toInt()
            init[56 + i] = (tailPlain[i].toInt() xor ks).toByte()
        }

        val parsed = TgWsProxyCrypto.parseClientHandshake(init, secretBytes)
        assertNotNull(parsed)
        assertEquals(2, parsed!!.dc)
        assertTrue(parsed.isMedia)
        assertFalse(parsed.isTest)

        // Wrong secret must be rejected
        val wrongSecret = ByteArray(16) { 0xFF.toByte() }
        assertNull(TgWsProxyCrypto.parseClientHandshake(init, wrongSecret))

        // Verify bidirectional payload re-encryption round-trip
        val msg = "hello-mtproto-payload".toByteArray()
        val onWire = msg.copyOf()
        enc.xorInPlace(onWire) // client encrypts after byte 64
        parsed.clientDecryptor.xorInPlace(onWire) // proxy decrypts
        assertArrayEquals(msg, onWire)
    }

    @Test
    fun `generateRelayInit produces valid upstream obfuscated2 packet`() {
        val protoBytes = byteArrayOf(0xDD.toByte(), 0xDD.toByte(), 0xDD.toByte(), 0xDD.toByte())
        val relay = TgWsProxyCrypto.generateRelayInit(protoBytes, dc = 4, isMedia = false)
        assertEquals(64, relay.initPacket.size)

        // Upstream Telegram server decrypts with plain key (no secret)
        val dec = TgWsProxyCrypto.AesCtrStream(
            relay.initPacket.copyOfRange(8, 40),
            relay.initPacket.copyOfRange(40, 56),
        )
        val plain = relay.initPacket.copyOf()
        dec.xorInPlace(plain)
        assertArrayEquals(protoBytes, plain.copyOfRange(56, 60))
        assertEquals(4, (plain[60].toInt() and 0xFF) or ((plain[61].toInt() and 0xFF) shl 8))
    }

    @Test
    fun `RFC 6455 masked WebSocket frame round-trips binary payload cleanly`() {
        val original = ByteArray(512) { (it and 0xFF).toByte() }
        val baos = ByteArrayOutputStream()
        TgWsProxyCrypto.writeClientWsFrame(
            baos,
            TgWsProxyCrypto.WS_OPCODE_BINARY,
            original,
            random = SecureRandom(),
        )
        val frame = TgWsProxyCrypto.readWsFrame(ByteArrayInputStream(baos.toByteArray()))
        assertNotNull(frame)
        assertEquals(TgWsProxyCrypto.WS_OPCODE_BINARY, frame!!.opcode)
        assertArrayEquals(original, frame.payload)
    }

    @Test
    fun `builds expected Telegram deep link and DC WebSocket domains`() {
        val secret = "0123456789abcdef0123456789abcdef"
        assertEquals(
            "tg://proxy?server=127.0.0.1&port=1443&secret=dd$secret",
            TgWsProxyCrypto.buildTelegramLink(1443, secret),
        )
        assertEquals(
            listOf("kws2-1.web.telegram.org", "kws2.web.telegram.org"),
            TgWsProxyCrypto.wsDomains(203, isMedia = true),
        )
    }
}