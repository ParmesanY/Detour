package com.v2ray.ang.detour

import com.google.gson.JsonParser
import java.nio.charset.StandardCharsets
import java.security.MessageDigest
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/**
 * Decodes `incy://crypt1/<payload>` deep links per the MIT-licensed `@incy/link-encoder` wire
 * format: `incy://crypt1/base64url(iv[12] || ciphertext || tag[16])` using AES-256-GCM over
 * compact JSON `{"n":"...","url":"https://...","v":1}`.
 *
 * Pure JVM + standard `javax.crypto` (no `java.util.Base64`, compatible with Android API 24+).
 */
object IncyLinkDecoder {

    private const val PREFIX = "incy://crypt1/"
    private const val SALT = "incydeepcrypt1v2026.06"
    private const val KEYMAT_A_SLICE_B64 = "7odqBjr3BNe0CfGRDZcxzBQZCB7AiZOgEnBVaHPh7y0="
    private const val KEYMAT_B_SLICE_B64 = "z1EN9DsquX6phHju5fGxz4DjpIT8k2kxbM2H5Ut5l7c="
    private const val EXPECTED_KEY_FINGERPRINT =
        "b6bf708471cc90043232967660aade86a50b4e57929db2e53c5fa34db624c08c"
    private const val IV_LEN = 12
    private const val TAG_LEN = 16

    data class DecodedLink(
        val url: String,
        val name: String? = null,
    )

    private val derivedKey: ByteArray by lazy {
        val sliceA = decodeBase64Bytes(KEYMAT_A_SLICE_B64)
            ?: error("Invalid keymat A")
        val sliceB = decodeBase64Bytes(KEYMAT_B_SLICE_B64)
            ?: error("Invalid keymat B")
        val saltBytes = SALT.toByteArray(StandardCharsets.UTF_8)
        val seed = ByteArray(saltBytes.size + sliceA.size + sliceB.size)
        System.arraycopy(saltBytes, 0, seed, 0, saltBytes.size)
        System.arraycopy(sliceA, 0, seed, saltBytes.size, sliceA.size)
        System.arraycopy(sliceB, 0, seed, saltBytes.size + sliceA.size, sliceB.size)

        val sha = MessageDigest.getInstance("SHA-256")
        val key = sha.digest(seed)
        val fp = sha.digest(key).joinToString("") { "%02x".format(it.toInt() and 0xFF) }
        check(fp == EXPECTED_KEY_FINGERPRINT) {
            "IncyLinkDecoder key fingerprint mismatch: $fp"
        }
        key
    }

    fun isCrypt1Link(raw: String?): Boolean =
        raw?.trim()?.startsWith(PREFIX, ignoreCase = true) == true

    /**
     * Decodes an `incy://crypt1/<payload>` link, or returns null if malformed or unauthenticated.
     */
    fun decode(raw: String?): DecodedLink? {
        val trimmed = raw?.trim().orEmpty()
        if (!trimmed.startsWith(PREFIX, ignoreCase = true)) return null
        val payload = trimmed.substring(PREFIX.length).trimEnd('/')
        if (payload.isEmpty()) return null

        val wire = decodeBase64Bytes(payload) ?: return null
        if (wire.size < IV_LEN + TAG_LEN + 1) return null

        val iv = wire.copyOfRange(0, IV_LEN)
        val ctAndTag = wire.copyOfRange(IV_LEN, wire.size)

        val plaintext = try {
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.DECRYPT_MODE, SecretKeySpec(derivedKey, "AES"), GCMParameterSpec(TAG_LEN * 8, iv))
            cipher.doFinal(ctAndTag)
        } catch (_: Exception) {
            return null
        }

        return try {
            val json = JsonParser.parseString(String(plaintext, StandardCharsets.UTF_8))
            if (!json.isJsonObject) return null
            val obj = json.asJsonObject
            val url = obj.get("url")?.takeIf { it.isJsonPrimitive }?.asString?.trim().orEmpty()
            if (url.isEmpty()) return null
            val name = obj.get("n")?.takeIf { it.isJsonPrimitive }?.asString?.trim()?.ifEmpty { null }
            DecodedLink(url = url, name = name)
        } catch (_: Exception) {
            null
        }
    }

    internal fun decodeBase64Bytes(input: String): ByteArray? {
        val clean = input.filter { !it.isWhitespace() }
            .replace('-', '+')
            .replace('_', '/')
        if (clean.isEmpty()) return null
        val padded = when (clean.length % 4) {
            0 -> clean
            2 -> "$clean=="
            3 -> "$clean="
            else -> return null
        }
        val maxLen = (padded.length / 4) * 3
        val out = ByteArray(maxLen)
        var outLen = 0
        var i = 0
        while (i < padded.length) {
            val c0 = base64Val(padded[i])
            val c1 = base64Val(padded[i + 1])
            val c2 = if (padded[i + 2] == '=') -2 else base64Val(padded[i + 2])
            val c3 = if (padded[i + 3] == '=') -2 else base64Val(padded[i + 3])
            if (c0 < 0 || c1 < 0 || c2 == -1 || c3 == -1) return null
            out[outLen++] = ((c0 shl 2) or (c1 shr 4)).toByte()
            if (c2 != -2) {
                out[outLen++] = (((c1 and 0x0F) shl 4) or (c2 shr 2)).toByte()
                if (c3 != -2) {
                    out[outLen++] = (((c2 and 0x03) shl 6) or c3).toByte()
                }
            }
            i += 4
        }
        return if (outLen == out.size) out else out.copyOf(outLen)
    }

    private fun base64Val(ch: Char): Int = when (ch) {
        in 'A'..'Z' -> ch - 'A'
        in 'a'..'z' -> ch - 'a' + 26
        in '0'..'9' -> ch - '0' + 52
        '+' -> 62
        '/' -> 63
        else -> -1
    }
}