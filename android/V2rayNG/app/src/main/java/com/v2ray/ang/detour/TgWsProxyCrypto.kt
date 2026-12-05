package com.v2ray.ang.detour

import java.io.EOFException
import java.io.InputStream
import java.io.OutputStream
import java.nio.charset.StandardCharsets
import java.security.MessageDigest
import java.security.SecureRandom
import javax.crypto.Cipher
import javax.crypto.spec.IvParameterSpec
import javax.crypto.spec.SecretKeySpec

/**
 * Pure-Kotlin MTProto obfuscated2 AES-256-CTR handshake & RFC 6455 WebSocket frame primitives
 * compatible with Telegram / AyuGram local MTProto proxy (`tg://proxy?...&secret=dd<32hex>`)
 * and Telegram WebSocket relays (`kws{dc}.web.telegram.org/apiws`).
 */
object TgWsProxyCrypto {

    const val DEFAULT_PORT = 1443
    const val FRONTING_SNI = "sprinthost.ru"
    const val WS_PATH = "/apiws"
    const val WS_PATH_TEST = "/apiws_test"
    const val HANDSHAKE_LEN = 64

    const val PROTO_ABRIDGED = 0xEFEFEFEF.toInt()
    const val PROTO_INTERMEDIATE = 0xEEEEEEEE.toInt()
    const val PROTO_PADDED_INTERMEDIATE = 0xDDDDDDDD.toInt()

    val DC_DEFAULT_IPS: Map<Int, String> = mapOf(
        1 to "149.154.175.50",
        2 to "149.154.167.51",
        3 to "149.154.175.100",
        4 to "149.154.167.91",
        5 to "149.154.171.5",
        203 to "91.105.192.100",
    )

    val DC_TEST_IPS: Map<Int, String> = mapOf(
        1 to "149.154.175.10",
        2 to "149.154.167.40",
        3 to "149.154.175.117",
    )

    private val RESERVED_4BYTE = setOf(
        0x44414548, // HEAD
        0x54534F50, // POST
        0x20544547, // GET 
        0x4954504F, // OPTI
        0xEEEEEEEE.toInt(),
        0xDDDDDDDD.toInt(),
        0x02010316, // TLS handshake prefix
    )

    class AesCtrStream(key: ByteArray, iv: ByteArray) {
        private val cipher: Cipher = Cipher.getInstance("AES/CTR/NoPadding").apply {
            init(Cipher.ENCRYPT_MODE, SecretKeySpec(key, "AES"), IvParameterSpec(iv))
        }

        @Synchronized
        fun xorInPlace(data: ByteArray, offset: Int = 0, length: Int = data.size - offset) {
            if (length <= 0) return
            val out = cipher.update(data, offset, length)
            if (out != null) {
                System.arraycopy(out, 0, data, offset, out.size)
            }
        }
    }

    data class ClientHandshake(
        val dc: Int,
        val isMedia: Boolean,
        val isTest: Boolean,
        val protoTagBytes: ByteArray,
        val clientDecryptor: AesCtrStream,
        val clientEncryptor: AesCtrStream,
    )

    data class RelayHandshake(
        val initPacket: ByteArray,
        val tgEncryptor: AesCtrStream,
        val tgDecryptor: AesCtrStream,
    )

    fun isValidProto(proto: Int): Boolean =
        proto == PROTO_ABRIDGED || proto == PROTO_INTERMEDIATE || proto == PROTO_PADDED_INTERMEDIATE

    fun generateRandomSecretHex(random: SecureRandom = SecureRandom()): String {
        val bytes = ByteArray(16)
        random.nextBytes(bytes)
        return bytes.joinToString("") { "%02x".format(it.toInt() and 0xFF) }
    }

    fun normalizeSecretHex(raw: String?): String {
        val clean = raw?.trim()?.lowercase()?.removePrefix("dd").orEmpty()
        if (clean.length == 32 && clean.all { it in '0'..'9' || it in 'a'..'f' }) {
            return clean
        }
        return ""
    }

    fun hexToBytes(hex: String): ByteArray {
        val clean = hex.trim()
        if (clean.length % 2 != 0) return ByteArray(0)
        return ByteArray(clean.length / 2) { i ->
            clean.substring(i * 2, i * 2 + 2).toInt(16).toByte()
        }
    }

    fun buildTelegramLink(port: Int, secretHex: String): String =
        "tg://proxy?server=127.0.0.1&port=$port&secret=dd$secretHex"

    fun buildWebProxyLink(port: Int, secretHex: String): String =
        "https://t.me/proxy?server=127.0.0.1&port=$port&secret=dd$secretHex"

    fun wsDomains(dc: Int, isMedia: Boolean): List<String> {
        val effectiveDc = if (dc == 203) 2 else dc
        return if (isMedia) {
            listOf("kws$effectiveDc-1.web.telegram.org", "kws$effectiveDc.web.telegram.org")
        } else {
            listOf("kws$effectiveDc.web.telegram.org", "kws$effectiveDc-1.web.telegram.org")
        }
    }

    fun resolveDcIp(dc: Int, isTest: Boolean): String? =
        if (isTest) DC_TEST_IPS[dc] else DC_DEFAULT_IPS[dc]

    /**
     * Parses a 64-byte MTProto obfuscated2 client handshake authenticated with [secretBytes].
     * Returns null when the handshake fails protocol verification (wrong secret or non-MTProto).
     */
    fun parseClientHandshake(handshake: ByteArray, secretBytes: ByteArray): ClientHandshake? {
        if (handshake.size != HANDSHAKE_LEN) return null

        val sha = MessageDigest.getInstance("SHA-256")
        sha.update(handshake, 8, 32)
        sha.update(secretBytes)
        val decKey = sha.digest()
        val decIv = handshake.copyOfRange(40, 56)

        val cltDecryptor = AesCtrStream(decKey, decIv)
        val decrypted = handshake.copyOf()
        cltDecryptor.xorInPlace(decrypted)

        val proto = readLeInt32(decrypted, 56)
        if (!isValidProto(proto)) return null

        val dcRaw = readLeInt16(decrypted, 60)
        var dc = kotlin.math.abs(dcRaw)
        val isMedia = dcRaw < 0
        val isTest = dc >= 10_000
        if (isTest) dc -= 10_000
        if (dc <= 0) return null

        val rev = ByteArray(48) { i -> handshake[8 + 47 - i] }
        sha.reset()
        sha.update(rev, 0, 32)
        sha.update(secretBytes)
        val encKey = sha.digest()
        val encIv = rev.copyOfRange(32, 48)
        val cltEncryptor = AesCtrStream(encKey, encIv)

        return ClientHandshake(
            dc = dc,
            isMedia = isMedia,
            isTest = isTest,
            protoTagBytes = decrypted.copyOfRange(56, 60),
            clientDecryptor = cltDecryptor,
            clientEncryptor = cltEncryptor,
        )
    }

    /**
     * Builds a fresh 64-byte plain MTProto obfuscated2 `relay_init` packet and matching upstream
     * AES-256-CTR streams for connecting to Telegram's WebSocket / TCP DC endpoint.
     */
    fun generateRelayInit(
        protoTagBytes: ByteArray,
        dc: Int,
        isMedia: Boolean,
        random: SecureRandom = SecureRandom(),
    ): RelayHandshake {
        val init = ByteArray(HANDSHAKE_LEN)
        while (true) {
            random.nextBytes(init)
            if ((init[0].toInt() and 0xFF) == 0xEF) continue
            if (readLeInt32(init, 0) in RESERVED_4BYTE) continue
            if (init[4].toInt() == 0 && init[5].toInt() == 0 && init[6].toInt() == 0 && init[7].toInt() == 0) continue
            break
        }

        val tgEnc = AesCtrStream(init.copyOfRange(8, 40), init.copyOfRange(40, 56))
        val rev = ByteArray(48) { i -> init[8 + 47 - i] }
        val tgDec = AesCtrStream(rev.copyOfRange(0, 32), rev.copyOfRange(32, 48))

        val dcIdx = if (isMedia) -dc else dc
        val tailPlain = ByteArray(8)
        System.arraycopy(protoTagBytes, 0, tailPlain, 0, 4)
        tailPlain[4] = (dcIdx and 0xFF).toByte()
        tailPlain[5] = ((dcIdx ushr 8) and 0xFF).toByte()
        val pad = ByteArray(2)
        random.nextBytes(pad)
        tailPlain[6] = pad[0]
        tailPlain[7] = pad[1]

        val encryptedFull = init.copyOf()
        tgEnc.xorInPlace(encryptedFull)
        for (i in 0 until 8) {
            val ks = (encryptedFull[56 + i].toInt() xor init[56 + i].toInt())
            init[56 + i] = (tailPlain[i].toInt() xor ks).toByte()
        }

        return RelayHandshake(
            initPacket = init,
            tgEncryptor = tgEnc,
            tgDecryptor = tgDec,
        )
    }

    // ---------- Minimal RFC 6455 WebSocket Framing ----------

    const val WS_OPCODE_CONT = 0x0
    const val WS_OPCODE_TEXT = 0x1
    const val WS_OPCODE_BINARY = 0x2
    const val WS_OPCODE_CLOSE = 0x8
    const val WS_OPCODE_PING = 0x9
    const val WS_OPCODE_PONG = 0xA

    data class WsFrame(val opcode: Int, val payload: ByteArray)

    fun writeClientWsFrame(
        out: OutputStream,
        opcode: Int,
        payload: ByteArray,
        offset: Int = 0,
        length: Int = payload.size - offset,
        random: SecureRandom = SecureRandom(),
    ) {
        val header = java.io.ByteArrayOutputStream(14)
        header.write(0x80 or (opcode and 0x0F))
        when {
            length < 126 -> header.write(0x80 or length)
            length <= 65535 -> {
                header.write(0x80 or 126)
                header.write((length ushr 8) and 0xFF)
                header.write(length and 0xFF)
            }
            else -> {
                header.write(0x80 or 127)
                val len64 = length.toLong()
                for (shift in 56 downTo 0 step 8) {
                    header.write(((len64 ushr shift) and 0xFFL).toInt())
                }
            }
        }
        val mask = ByteArray(4)
        random.nextBytes(mask)
        header.write(mask)

        val masked = ByteArray(length)
        for (i in 0 until length) {
            masked[i] = (payload[offset + i].toInt() xor mask[i and 3].toInt()).toByte()
        }

        synchronized(out) {
            out.write(header.toByteArray())
            if (length > 0) out.write(masked)
            out.flush()
        }
    }

    fun readWsFrame(input: InputStream): WsFrame? {
        val b0 = input.read()
        if (b0 < 0) return null
        val b1 = input.read()
        if (b1 < 0) return null

        val opcode = b0 and 0x0F
        val masked = (b1 and 0x80) != 0
        var len = (b1 and 0x7F).toLong()
        if (len == 126L) {
            val h = readFullyBytes(input, 2) ?: return null
            len = (((h[0].toInt() and 0xFF) shl 8) or (h[1].toInt() and 0xFF)).toLong()
        } else if (len == 127L) {
            val h = readFullyBytes(input, 8) ?: return null
            len = 0L
            for (i in 0 until 8) {
                len = (len shl 8) or (h[i].toLong() and 0xFFL)
            }
        }
        if (len < 0L || len > 16L * 1024L * 1024L) {
            throw EOFException("WS frame too large: $len")
        }

        val mask = if (masked) (readFullyBytes(input, 4) ?: return null) else null
        val payload = if (len > 0L) (readFullyBytes(input, len.toInt()) ?: return null) else ByteArray(0)
        if (mask != null) {
            for (i in payload.indices) {
                payload[i] = (payload[i].toInt() xor mask[i and 3].toInt()).toByte()
            }
        }
        return WsFrame(opcode = opcode, payload = payload)
    }

    fun readFullyBytes(input: InputStream, count: Int): ByteArray? {
        val buf = ByteArray(count)
        var pos = 0
        while (pos < count) {
            val n = input.read(buf, pos, count - pos)
            if (n < 0) return null
            pos += n
        }
        return buf
    }

    fun encodeBase64Standard(bytes: ByteArray): String {
        val table = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/"
        val sb = StringBuilder(((bytes.size + 2) / 3) * 4)
        var i = 0
        while (i < bytes.size) {
            val b0 = bytes[i].toInt() and 0xFF
            val has1 = i + 1 < bytes.size
            val has2 = i + 2 < bytes.size
            val b1 = if (has1) bytes[i + 1].toInt() and 0xFF else 0
            val b2 = if (has2) bytes[i + 2].toInt() and 0xFF else 0
            sb.append(table[(b0 ushr 2) and 0x3F])
            sb.append(table[((b0 and 0x03) shl 4) or ((b1 ushr 4) and 0x0F)])
            sb.append(if (has1) table[((b1 and 0x0F) shl 2) or ((b2 ushr 6) and 0x03)] else '=')
            sb.append(if (has2) table[b2 and 0x3F] else '=')
            i += 3
        }
        return sb.toString()
    }

    fun buildWsUpgradeRequest(host: String, path: String, random: SecureRandom = SecureRandom()): ByteArray {
        val keyBytes = ByteArray(16)
        random.nextBytes(keyBytes)
        val wsKey = encodeBase64Standard(keyBytes)
        val req = "GET $path HTTP/1.1\r\n" +
            "Host: $host\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            "Sec-WebSocket-Key: $wsKey\r\n" +
            "Sec-WebSocket-Version: 13\r\n" +
            "Sec-WebSocket-Protocol: binary\r\n\r\n"
        return req.toByteArray(StandardCharsets.US_ASCII)
    }

    private fun readLeInt32(b: ByteArray, off: Int): Int =
        (b[off].toInt() and 0xFF) or
            ((b[off + 1].toInt() and 0xFF) shl 8) or
            ((b[off + 2].toInt() and 0xFF) shl 16) or
            ((b[off + 3].toInt() and 0xFF) shl 24)

    private fun readLeInt16(b: ByteArray, off: Int): Int {
        val v = (b[off].toInt() and 0xFF) or ((b[off + 1].toInt() and 0xFF) shl 8)
        return if ((v and 0x8000) != 0) v - 0x10000 else v
    }
}