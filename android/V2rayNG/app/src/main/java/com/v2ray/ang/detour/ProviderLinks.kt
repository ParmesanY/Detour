package com.v2ray.ang.detour

import java.net.URLDecoder
import java.nio.charset.StandardCharsets

/**
 * Compatibility with VPN provider deep-links and clipboard import detection:
 * supports `happ://`, `incy://`, `v2raytun://`, `sub://`, `hiddify://`, `streisand://`,
 * `clash://`, `sing-box://`, and `v2rayng://` deep-links, plus direct share URIs.
 */
object ProviderLinks {

    enum class CandidateKind {
        SUBSCRIPTION_LINK,
        SERVER_CONFIG,
    }

    data class ClipboardCandidate(
        val kind: CandidateKind,
        val preview: String,
        val payload: String,
        val count: Int,
        val fingerprint: Int,
    )

    private val DEEP_LINK_PREFIXES = listOf(
        "happ://add/",
        "happ://import/",
        "incy://add/",
        "incy://import/",
        "v2raytun://import/",
        "v2raytun://add/",
        "hiddify://import/",
        "streisand://import/",
        "clash://install-config?url=",
        "sing-box://import-remote-profile?url=",
        "v2rayng://install-config?url=",
        "v2rayng://install-sub?url=",
    )

    private val SERVER_URI_PREFIXES = listOf(
        "vless://",
        "vmess://",
        "trojan://",
        "ss://",
        "ssr://",
        "hy2://",
        "hysteria2://",
        "tuic://",
        "wireguard://",
        "wg://",
        "socks://",
    )

    /**
     * Extracts the underlying subscription URL or server URI from a provider deep-link,
     * or returns null if [raw] is not a supported deep-link.
     */
    fun extractImportPayload(raw: String?): String? {
        val s = raw?.trim()
        if (s.isNullOrEmpty()) return null

        // Handle sub://<url-or-base64>
        if (s.startsWith("sub://", ignoreCase = true)) {
            val rest = s.substring(6).trim()
            if (rest.isEmpty()) return null
            if (isHttpOrServerUri(rest)) return rest
            val decoded = decodeBase64Utf8(rest)?.trim()
            if (!decoded.isNullOrEmpty() && isHttpOrServerUri(decoded)) {
                return decoded
            }
            val urlDecoded = safeUrlDecode(rest).trim()
            return urlDecoded.takeIf { isHttpOrServerUri(it) }
        }

        for (prefix in DEEP_LINK_PREFIXES) {
            if (!s.startsWith(prefix, ignoreCase = true)) continue
            var rest = s.substring(prefix.length).trim()
            if (rest.isEmpty()) return null

            // Strip trailing query params such as "&name=..." added by sing-box/clash/v2rayng links
            val ampIdx = rest.indexOf("&name=", ignoreCase = true)
            if (ampIdx > 0) {
                rest = rest.substring(0, ampIdx)
            }
            if (!isHttpOrServerUri(rest)) {
                rest = safeUrlDecode(rest).trim()
            }
            return rest.takeIf { isHttpOrServerUri(it) }
        }
        return null
    }

    /**
     * Rewrites any provider deep-link lines inside [raw] into their extracted URLs/URIs so
     * standard subscription and batch-config importers handle them seamlessly.
     */
    fun normalizeImportText(raw: String?): String {
        if (raw.isNullOrBlank()) return raw.orEmpty()
        val lines = raw.lines()
        var changed = false
        val mapped = lines.map { line ->
            val extracted = extractImportPayload(line)
            if (extracted != null) {
                changed = true
                extracted
            } else {
                line
            }
        }
        return if (changed) mapped.joinToString("\n") else raw
    }

    /**
     * Inspects clipboard text and returns a [ClipboardCandidate] only when the clipboard clearly
     * contains a VPN subscription deep-link or direct server share URI(s). Plain web links are
     * intentionally ignored to avoid nuisance banners.
     */
    fun detectClipboardCandidate(raw: String?): ClipboardCandidate? {
        val trimmed = raw?.trim()
        if (trimmed.isNullOrEmpty() || trimmed.length > 65_536) return null

        val lines = trimmed.lines().map { it.trim() }.filter { it.isNotEmpty() }
        if (lines.isEmpty()) return null

        // Check for provider deep-link(s) first
        val deepLinks = lines.mapNotNull { extractImportPayload(it) }
        if (deepLinks.isNotEmpty()) {
            val first = deepLinks.first()
            val schemeEnd = lines.first().indexOf("://").coerceAtLeast(0)
            val schemeLabel = if (schemeEnd > 0) lines.first().substring(0, schemeEnd).lowercase() else "sub"
            val hostPreview = extractHostPreview(first)
            return ClipboardCandidate(
                kind = CandidateKind.SUBSCRIPTION_LINK,
                preview = if (hostPreview.isNotEmpty()) "$schemeLabel · $hostPreview" else schemeLabel,
                payload = deepLinks.joinToString("\n"),
                count = deepLinks.size,
                fingerprint = trimmed.hashCode(),
            )
        }

        // Check for direct server share URIs
        val serverLines = lines.filter { isServerUri(it) }
        if (serverLines.isNotEmpty()) {
            val first = serverLines.first()
            val proto = first.substringBefore("://").uppercase()
            val label = extractRemarkOrHost(first)
            return ClipboardCandidate(
                kind = CandidateKind.SERVER_CONFIG,
                preview = if (label.isNotEmpty()) "$proto · $label" else proto,
                payload = serverLines.joinToString("\n"),
                count = serverLines.size,
                fingerprint = trimmed.hashCode(),
            )
        }

        return null
    }

    private fun isServerUri(s: String): Boolean =
        SERVER_URI_PREFIXES.any { s.startsWith(it, ignoreCase = true) }

    private fun isHttpOrServerUri(s: String): Boolean =
        s.startsWith("https://", ignoreCase = true) ||
            s.startsWith("http://", ignoreCase = true) ||
            isServerUri(s)

    private fun safeUrlDecode(value: String): String = try {
        URLDecoder.decode(value, "UTF-8")
    } catch (_: Exception) {
        value
    }

    private fun extractHostPreview(url: String): String {
        val noScheme = url.substringAfter("://", "")
        return noScheme.substringBefore("/").substringBefore("?").substringBefore("#").take(36)
    }

    private fun extractRemarkOrHost(uri: String): String {
        val hashIdx = uri.lastIndexOf('#')
        if (hashIdx in 0 until uri.lastIndex) {
            val remark = safeUrlDecode(uri.substring(hashIdx + 1)).trim()
            if (remark.isNotEmpty()) return remark.take(36)
        }
        val afterAt = uri.substringAfter("@", "")
        if (afterAt.isNotEmpty()) {
            return afterAt.substringBefore("?").substringBefore("#").substringBefore("/").take(32)
        }
        return ""
    }

    /**
     * Pure RFC 4648 Base64 / Base64URL decoder compatible with Android API 21+ and JVM unit tests.
     */
    internal fun decodeBase64Utf8(input: String): String? {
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
        val out = ByteArray((padded.length / 4) * 3)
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
        return String(out, 0, outLen, StandardCharsets.UTF_8)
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