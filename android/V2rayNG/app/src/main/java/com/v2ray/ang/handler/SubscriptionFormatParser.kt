package com.v2ray.ang.handler

import com.google.gson.JsonArray
import com.google.gson.JsonElement
import com.google.gson.JsonObject
import com.google.gson.JsonParser
import com.v2ray.ang.AppConfig
import com.v2ray.ang.dto.entities.ProfileItem
import com.v2ray.ang.enums.EConfigType
import com.v2ray.ang.enums.NetworkType

/**
 * Parses structured subscription formats used by Clash / Mihomo (YAML `proxies:` section) and
 * sing-box (JSON `outbounds:` array) into standard Detour [ProfileItem]s without adding
 * third-party YAML runtime dependencies.
 */
object SubscriptionFormatParser {

    private val SINGBOX_SKIP_TYPES = setOf(
        "direct", "block", "dns", "selector", "urltest", "tun", "mixed",
    )

    fun parse(raw: String?): List<ProfileItem> {
        val text = raw?.trim()?.removePrefix("\uFEFF").orEmpty()
        if (text.isEmpty()) return emptyList()

        if (text.startsWith("{") || text.startsWith("[")) {
            val sb = parseSingBoxJson(text)
            if (sb.isNotEmpty()) return sb
        }

        if (looksLikeClashYaml(text)) {
            val clash = parseClashYaml(text)
            if (clash.isNotEmpty()) return clash
        }

        return emptyList()
    }

    internal fun looksLikeClashYaml(text: String): Boolean {
        return text.lines().any { line ->
            val t = line.trimStart()
            t == "proxies:" || t.startsWith("proxies:")
        }
    }

    // ---------- sing-box JSON ----------

    internal fun parseSingBoxJson(text: String): List<ProfileItem> {
        val root = runCatching { JsonParser.parseString(text) }.getOrNull() ?: return emptyList()
        val outbounds: JsonArray = when {
            root.isJsonObject -> root.asJsonObject.getAsJsonArray("outbounds") ?: return emptyList()
            root.isJsonArray -> root.asJsonArray
            else -> return emptyList()
        }
        val result = mutableListOf<ProfileItem>()
        for (elem in outbounds) {
            val obj = elem.takeIf { it.isJsonObject }?.asJsonObject ?: continue
            parseSingBoxOutbound(obj)?.let { result.add(it) }
        }
        return result
    }

    private fun parseSingBoxOutbound(obj: JsonObject): ProfileItem? {
        val type = obj.str("type")?.lowercase() ?: return null
        if (type in SINGBOX_SKIP_TYPES) return null

        val server = obj.str("server")?.takeIf { it.isNotBlank() } ?: return null
        val port = obj.intStr("server_port") ?: return null
        val remarks = obj.str("tag")?.takeIf { it.isNotBlank() } ?: "$server:$port"

        val profile = when (type) {
            "vless" -> ProfileItem.create(EConfigType.VLESS).apply {
                password = obj.str("uuid") ?: return null
                method = "none"
                flow = obj.str("flow")
            }
            "vmess" -> ProfileItem.create(EConfigType.VMESS).apply {
                password = obj.str("uuid") ?: return null
                method = obj.str("security") ?: "auto"
            }
            "trojan" -> ProfileItem.create(EConfigType.TROJAN).apply {
                password = obj.str("password") ?: return null
            }
            "shadowsocks" -> ProfileItem.create(EConfigType.SHADOWSOCKS).apply {
                method = obj.str("method") ?: return null
                password = obj.str("password") ?: return null
            }
            "hysteria2" -> ProfileItem.create(EConfigType.HYSTERIA2).apply {
                password = obj.str("password") ?: return null
                val obfs = obj.obj("obfs")
                if (obfs?.str("type").equals("salamander", ignoreCase = true)) {
                    obfsPassword = obfs?.str("password")
                }
                obj.intStr("up_mbps")?.let { bandwidthUp = "${it} mbps" }
                obj.intStr("down_mbps")?.let { bandwidthDown = "${it} mbps" }
            }
            "wireguard" -> ProfileItem.create(EConfigType.WIREGUARD).apply {
                secretKey = obj.str("private_key") ?: return null
                publicKey = obj.str("peer_public_key") ?: return null
                preSharedKey = obj.str("pre_shared_key")
                localAddress = obj.strList("local_address")?.joinToString(",")
                mtu = obj.get("mtu")?.takeIf { it.isJsonPrimitive }?.asInt
                obj.get("reserved")?.takeIf { it.isJsonArray }?.asJsonArray?.let { arr ->
                    reserved = arr.mapNotNull { runCatching { it.asInt }.getOrNull() }.joinToString(",")
                }
            }
            "socks" -> ProfileItem.create(EConfigType.SOCKS).apply {
                username = obj.str("username")
                password = obj.str("password")
            }
            else -> return null
        }

        profile.remarks = remarks
        profile.server = server
        profile.serverPort = port

        // Transport
        val transport = obj.obj("transport")
        if (transport != null) {
            when (transport.str("type")?.lowercase()) {
                "ws" -> {
                    profile.network = NetworkType.WS.type
                    profile.path = transport.str("path")
                    profile.host = transport.obj("headers")?.str("Host") ?: transport.obj("headers")?.str("host")
                }
                "grpc" -> {
                    profile.network = NetworkType.GRPC.type
                    profile.serviceName = transport.str("service_name")
                }
                "httpupgrade" -> {
                    profile.network = NetworkType.HTTP_UPGRADE.type
                    profile.path = transport.str("path")
                    profile.host = transport.str("host") ?: transport.obj("headers")?.str("Host")
                }
                "http" -> {
                    profile.network = NetworkType.H2.type
                    profile.path = transport.str("path")
                    profile.host = transport.strList("host")?.firstOrNull() ?: transport.str("host")
                }
                "xhttp", "splithttp" -> {
                    profile.network = NetworkType.XHTTP.type
                    profile.path = transport.str("path")
                    profile.host = transport.str("host")
                    profile.xhttpMode = transport.str("mode")
                }
                else -> profile.network = NetworkType.TCP.type
            }
        } else if (profile.network == null && profile.configType in setOf(EConfigType.VLESS, EConfigType.VMESS, EConfigType.TROJAN)) {
            profile.network = NetworkType.TCP.type
        }

        // TLS / Reality
        val tls = obj.obj("tls")
        if (tls != null && tls.bool("enabled") == true) {
            profile.sni = tls.str("server_name")
            profile.insecure = tls.bool("insecure")
            profile.alpn = tls.strList("alpn")?.joinToString(",")
            profile.fingerPrint = tls.obj("utls")?.str("fingerprint")

            val reality = tls.obj("reality")
            if (reality != null && reality.bool("enabled") == true) {
                profile.security = AppConfig.REALITY
                profile.publicKey = reality.str("public_key")
                profile.shortId = reality.str("short_id")
            } else {
                profile.security = AppConfig.TLS
            }
        } else if (profile.configType == EConfigType.HYSTERIA2) {
            profile.security = AppConfig.TLS
            tls?.str("server_name")?.let { profile.sni = it }
            tls?.bool("insecure")?.let { profile.insecure = it }
            tls?.strList("alpn")?.let { profile.alpn = it.joinToString(",") }
        }

        return profile
    }

    // ---------- Clash / Mihomo YAML ----------

    internal fun parseClashYaml(text: String): List<ProfileItem> {
        val proxyMaps = extractClashProxyMaps(text)
        if (proxyMaps.isEmpty()) return emptyList()
        return proxyMaps.mapNotNull(::buildProfileFromClashMap)
    }

    private fun extractClashProxyMaps(text: String): List<Map<String, Any?>> {
        val lines = text.lines()
        val proxiesIdx = lines.indexOfFirst { line ->
            val trimmed = line.trimStart()
            (line.length - trimmed.length == 0) && (trimmed == "proxies:" || trimmed.startsWith("proxies:"))
        }
        if (proxiesIdx < 0) return emptyList()

        val items = mutableListOf<Map<String, Any?>>()
        var current: MutableMap<String, Any?>? = null
        var currentNestedKey: String? = null
        var currentNestedIndent = -1
        var currentSubNestedKey: String? = null
        var currentSubNestedIndent = -1
        var itemIndent = -1

        fun flushCurrent() {
            current?.takeIf { it.isNotEmpty() }?.let { items.add(it) }
            current = null
            currentNestedKey = null
            currentNestedIndent = -1
            currentSubNestedKey = null
            currentSubNestedIndent = -1
        }

        for (idx in (proxiesIdx + 1) until lines.size) {
            val rawLine = lines[idx]
            val trimmed = rawLine.trim()
            if (trimmed.isEmpty() || trimmed.startsWith("#")) continue

            val indent = rawLine.indexOfFirst { !it.isWhitespace() }.coerceAtLeast(0)
            // Next top-level YAML key terminates proxies:
            if (indent == 0 && !trimmed.startsWith("-")) {
                break
            }

            if (trimmed.startsWith("- ") || trimmed == "-") {
                if (itemIndent < 0) itemIndent = indent
                if (indent <= itemIndent) {
                    flushCurrent()
                    val afterDash = trimmed.removePrefix("-").trim()
                    if (afterDash.startsWith("{") && afterDash.endsWith("}")) {
                        parseInlineYamlMap(afterDash)?.let { items.add(it) }
                    } else {
                        val map = linkedMapOf<String, Any?>()
                        current = map
                        if (afterDash.isNotEmpty()) {
                            parseKeyValue(afterDash)?.let { (k, v) -> map[k] = v }
                        }
                    }
                    continue
                } else if (current != null && currentNestedKey != null) {
                    // List item inside a nested key (e.g., alpn:\n - h2)
                    val listVal = unquoteYaml(trimmed.removePrefix("-").trim())
                    val existing = current!![currentNestedKey!!]
                    if (existing is MutableList<*>) {
                        @Suppress("UNCHECKED_CAST")
                        (existing as MutableList<Any?>).add(listVal)
                    } else {
                        current!![currentNestedKey!!] = mutableListOf<Any?>(listVal)
                    }
                    continue
                }
            }

            val map = current ?: continue
            val kv = parseKeyValue(trimmed) ?: continue
            val (key, value) = kv

            when {
                currentSubNestedKey != null && indent > currentSubNestedIndent -> {
                    @Suppress("UNCHECKED_CAST")
                    val parent = map[currentNestedKey!!] as? MutableMap<String, Any?>
                    @Suppress("UNCHECKED_CAST")
                    val sub = parent?.get(currentSubNestedKey!!) as? MutableMap<String, Any?>
                    sub?.put(key, value)
                }
                currentNestedKey != null && indent > currentNestedIndent -> {
                    currentSubNestedKey = null
                    currentSubNestedIndent = -1
                    @Suppress("UNCHECKED_CAST")
                    val nested = (map[currentNestedKey!!] as? MutableMap<String, Any?>)
                        ?: linkedMapOf<String, Any?>().also { map[currentNestedKey!!] = it }
                    if (value == null) {
                        nested[key] = linkedMapOf<String, Any?>()
                        currentSubNestedKey = key
                        currentSubNestedIndent = indent
                    } else {
                        nested[key] = value
                    }
                }
                else -> {
                    currentNestedKey = null
                    currentNestedIndent = -1
                    currentSubNestedKey = null
                    currentSubNestedIndent = -1
                    if (value == null) {
                        map[key] = linkedMapOf<String, Any?>()
                        currentNestedKey = key
                        currentNestedIndent = indent
                    } else {
                        map[key] = value
                    }
                }
            }
        }
        flushCurrent()
        return items
    }

    private fun parseInlineYamlMap(flow: String): Map<String, Any?>? {
        // First try strict JSON parse in case the inline entry is valid JSON
        runCatching {
            val obj = JsonParser.parseString(flow)
            if (obj.isJsonObject) return jsonObjectToMap(obj.asJsonObject)
        }
        // Fallback lightweight YAML flow-map parser `{a: b, opts: {c: d}, alpn: [h2, http/1.1]}`
        val inner = flow.trim().removePrefix("{").removeSuffix("}").trim()
        if (inner.isEmpty()) return null
        val map = linkedMapOf<String, Any?>()
        for (part in splitTopLevel(inner, ',')) {
            val kv = parseKeyValue(part.trim()) ?: continue
            map[kv.first] = kv.second
        }
        return map.takeIf { it.isNotEmpty() }
    }

    private fun parseKeyValue(line: String): Pair<String, Any?>? {
        val colon = findUnquotedColon(line)
        if (colon <= 0) return null
        val key = unquoteYaml(line.substring(0, colon).trim())
        if (key.isEmpty()) return null
        val rawVal = stripInlineComment(line.substring(colon + 1)).trim()
        val parsedVal: Any? = when {
            rawVal.isEmpty() -> null
            rawVal.startsWith("{") && rawVal.endsWith("}") -> parseInlineYamlMap(rawVal)
            rawVal.startsWith("[") && rawVal.endsWith("]") -> {
                val inside = rawVal.removePrefix("[").removeSuffix("]").trim()
                if (inside.isEmpty()) emptyList<String>()
                else splitTopLevel(inside, ',').map { unquoteYaml(it.trim()) }
            }
            else -> unquoteYaml(rawVal)
        }
        return key to parsedVal
    }

    private fun buildProfileFromClashMap(m: Map<String, Any?>): ProfileItem? {
        val type = m.strVal("type")?.lowercase() ?: return null
        val server = m.strVal("server")?.takeIf { it.isNotBlank() } ?: return null
        val port = m.strVal("port")?.takeIf { it.toIntOrNull() in 1..65535 } ?: return null
        val remarks = m.strVal("name")?.takeIf { it.isNotBlank() } ?: "$server:$port"

        val profile = when (type) {
            "vless" -> ProfileItem.create(EConfigType.VLESS).apply {
                password = m.strVal("uuid") ?: return null
                method = "none"
                flow = m.strVal("flow")
            }
            "vmess" -> ProfileItem.create(EConfigType.VMESS).apply {
                password = m.strVal("uuid") ?: return null
                method = m.strVal("cipher") ?: "auto"
            }
            "trojan" -> ProfileItem.create(EConfigType.TROJAN).apply {
                password = m.strVal("password") ?: return null
            }
            "ss", "shadowsocks" -> ProfileItem.create(EConfigType.SHADOWSOCKS).apply {
                method = m.strVal("cipher") ?: return null
                password = m.strVal("password") ?: return null
            }
            "hysteria2", "hy2" -> ProfileItem.create(EConfigType.HYSTERIA2).apply {
                password = m.strVal("password") ?: return null
                if (m.strVal("obfs").equals("salamander", ignoreCase = true)) {
                    obfsPassword = m.strVal("obfs-password")
                }
                bandwidthUp = m.strVal("up")
                bandwidthDown = m.strVal("down")
                portHopping = m.strVal("ports")
            }
            "wireguard" -> ProfileItem.create(EConfigType.WIREGUARD).apply {
                secretKey = m.strVal("private-key") ?: return null
                publicKey = m.strVal("public-key") ?: return null
                preSharedKey = m.strVal("pre-shared-key")
                val ips = listOfNotNull(m.strVal("ip"), m.strVal("ipv6")).filter { it.isNotBlank() }
                if (ips.isNotEmpty()) localAddress = ips.joinToString(",")
                mtu = m.strVal("mtu")?.toIntOrNull()
                m.listVal("reserved")?.let { reserved = it.joinToString(",") }
            }
            "socks5", "socks" -> ProfileItem.create(EConfigType.SOCKS).apply {
                username = m.strVal("username")
                password = m.strVal("password")
            }
            else -> return null
        }

        profile.remarks = remarks
        profile.server = server
        profile.serverPort = port

        val net = m.strVal("network")?.lowercase()
        when (net) {
            "ws" -> {
                profile.network = NetworkType.WS.type
                val ws = m.mapVal("ws-opts")
                profile.path = ws?.strVal("path")
                profile.host = ws?.mapVal("headers")?.let { it.strVal("Host") ?: it.strVal("host") }
            }
            "grpc" -> {
                profile.network = NetworkType.GRPC.type
                profile.serviceName = m.mapVal("grpc-opts")?.strVal("grpc-service-name")
            }
            "h2", "http" -> {
                profile.network = NetworkType.H2.type
                val opts = m.mapVal("h2-opts") ?: m.mapVal("http-opts")
                profile.path = opts?.listVal("path")?.firstOrNull() ?: opts?.strVal("path")
                profile.host = opts?.listVal("host")?.firstOrNull()
                    ?: opts?.mapVal("headers")?.let { it.strVal("Host") ?: it.strVal("host") }
            }
            "xhttp", "splithttp" -> {
                profile.network = NetworkType.XHTTP.type
                val opts = m.mapVal("xhttp-opts") ?: m.mapVal("splithttp-opts")
                profile.path = opts?.strVal("path")
                profile.host = opts?.strVal("host")
                profile.xhttpMode = opts?.strVal("mode")
            }
            else -> if (profile.configType in setOf(EConfigType.VLESS, EConfigType.VMESS, EConfigType.TROJAN)) {
                profile.network = NetworkType.TCP.type
            }
        }

        val reality = m.mapVal("reality-opts")
        val tlsOn = m.boolVal("tls") == true || profile.configType == EConfigType.TROJAN || profile.configType == EConfigType.HYSTERIA2
        if (reality != null && !reality.strVal("public-key").isNullOrBlank()) {
            profile.security = AppConfig.REALITY
            profile.publicKey = reality.strVal("public-key")
            profile.shortId = reality.strVal("short-id")
        } else if (tlsOn) {
            profile.security = AppConfig.TLS
        }

        profile.sni = m.strVal("servername") ?: m.strVal("sni")
        profile.fingerPrint = m.strVal("client-fingerprint") ?: m.strVal("fingerprint")
        profile.insecure = m.boolVal("skip-cert-verify")
        profile.alpn = m.listVal("alpn")?.joinToString(",")

        return profile
    }

    // ---------- Helpers ----------

    private fun jsonObjectToMap(obj: JsonObject): Map<String, Any?> {
        val out = linkedMapOf<String, Any?>()
        for ((k, v) in obj.entrySet()) {
            out[k] = when {
                v.isJsonObject -> jsonObjectToMap(v.asJsonObject)
                v.isJsonArray -> v.asJsonArray.mapNotNull { el ->
                    if (el.isJsonPrimitive) el.asString else null
                }
                v.isJsonPrimitive -> v.asString
                else -> null
            }
        }
        return out
    }

    private fun JsonObject.str(key: String): String? =
        get(key)?.takeIf { it.isJsonPrimitive }?.asString

    private fun JsonObject.intStr(key: String): String? =
        get(key)?.takeIf { it.isJsonPrimitive }?.asJsonPrimitive?.let { p ->
            if (p.isNumber) p.asInt.toString() else p.asString.trim().takeIf { it.toIntOrNull() != null }
        }

    private fun JsonObject.bool(key: String): Boolean? =
        get(key)?.takeIf { it.isJsonPrimitive }?.asJsonPrimitive?.let { p ->
            if (p.isBoolean) p.asBoolean else p.asString.equals("true", ignoreCase = true)
        }

    private fun JsonObject.obj(key: String): JsonObject? =
        get(key)?.takeIf { it.isJsonObject }?.asJsonObject

    private fun JsonObject.strList(key: String): List<String>? {
        val el: JsonElement = get(key) ?: return null
        return when {
            el.isJsonArray -> el.asJsonArray.mapNotNull { if (it.isJsonPrimitive) it.asString else null }
            el.isJsonPrimitive -> listOf(el.asString)
            else -> null
        }
    }

    private fun Map<String, Any?>.strVal(key: String): String? =
        when (val v = this[key]) {
            is String -> v.ifBlank { null }
            is Number, is Boolean -> v.toString()
            else -> null
        }

    private fun Map<String, Any?>.boolVal(key: String): Boolean? =
        when (val v = this[key]) {
            is Boolean -> v
            is String -> when (v.lowercase()) {
                "true", "yes", "1" -> true
                "false", "no", "0" -> false
                else -> null
            }
            else -> null
        }

    @Suppress("UNCHECKED_CAST")
    private fun Map<String, Any?>.mapVal(key: String): Map<String, Any?>? =
        this[key] as? Map<String, Any?>

    private fun Map<String, Any?>.listVal(key: String): List<String>? =
        when (val v = this[key]) {
            is List<*> -> v.mapNotNull { it?.toString()?.takeIf(String::isNotBlank) }
            is String -> v.split(',').map { it.trim() }.filter { it.isNotEmpty() }
            else -> null
        }

    private fun findUnquotedColon(s: String): Int {
        var quote: Char? = null
        for (i in s.indices) {
            val ch = s[i]
            if (quote != null) {
                if (ch == quote && (i == 0 || s[i - 1] != '\\')) quote = null
            } else if (ch == '"' || ch == '\'') {
                quote = ch
            } else if (ch == ':' && (i + 1 == s.length || s[i + 1].isWhitespace())) {
                return i
            }
        }
        // Fallback for compact flow maps like `{type:vless}`
        quote = null
        for (i in s.indices) {
            val ch = s[i]
            if (quote != null) {
                if (ch == quote && (i == 0 || s[i - 1] != '\\')) quote = null
            } else if (ch == '"' || ch == '\'') {
                quote = ch
            } else if (ch == ':') {
                return i
            }
        }
        return -1
    }

    private fun stripInlineComment(s: String): String {
        var quote: Char? = null
        var depth = 0
        for (i in s.indices) {
            val ch = s[i]
            if (quote != null) {
                if (ch == quote && (i == 0 || s[i - 1] != '\\')) quote = null
            } else {
                when (ch) {
                    '"', '\'' -> quote = ch
                    '{', '[' -> depth++
                    '}', ']' -> if (depth > 0) depth--
                    '#' -> if (depth == 0 && (i == 0 || s[i - 1].isWhitespace())) return s.substring(0, i)
                }
            }
        }
        return s
    }

    private fun splitTopLevel(s: String, sep: Char): List<String> {
        val parts = mutableListOf<String>()
        var quote: Char? = null
        var depth = 0
        var start = 0
        for (i in s.indices) {
            val ch = s[i]
            if (quote != null) {
                if (ch == quote && (i == 0 || s[i - 1] != '\\')) quote = null
            } else {
                when (ch) {
                    '"', '\'' -> quote = ch
                    '{', '[' -> depth++
                    '}', ']' -> if (depth > 0) depth--
                    sep -> if (depth == 0) {
                        parts.add(s.substring(start, i))
                        start = i + 1
                    }
                }
            }
        }
        parts.add(s.substring(start))
        return parts
    }

    private fun unquoteYaml(s: String): String {
        val t = s.trim()
        if (t.length >= 2 && ((t.startsWith("\"") && t.endsWith("\"")) || (t.startsWith("'") && t.endsWith("'")))) {
            return t.substring(1, t.length - 1)
                .replace("\\\"", "\"")
                .replace("''", "'")
        }
        return t
    }
}