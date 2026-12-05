package com.v2ray.ang.detour

import java.net.HttpURLConnection
import java.net.InetSocketAddress
import java.net.Proxy
import java.net.Socket
import java.net.URL
import java.util.concurrent.TimeUnit

/**
 * Direct-ISP network diagnostics for Russian mobile and fixed-line operators.
 *
 * Because Detour excludes its own UID from Android's VpnService tunnel, direct probes from the
 * UI process measure the physical ISP connection cleanly even while the VPN is connected.
 */
object NetworkDiagnostics {

    private const val HTTP_TIMEOUT_MS = 4000
    private const val TCP_TIMEOUT_MS = 3000

    enum class Verdict {
        NO_INTERNET,
        RU_WHITELIST_ONLY,
        DPI_RESTRICTED,
        OPEN,
    }

    data class ProbeOutcome(
        val reachable: Boolean,
        val latencyMs: Long = -1L,
        val detail: String = "",
    )

    data class Report(
        val ruDirect: ProbeOutcome,
        val foreignDirect: ProbeOutcome,
        val youtubeDirect: ProbeOutcome,
        val warpMasqueTcp: ProbeOutcome,
    )

    fun classify(report: Report): Verdict {
        if (!report.ruDirect.reachable && !report.foreignDirect.reachable && !report.youtubeDirect.reachable) {
            return Verdict.NO_INTERNET
        }
        if (report.ruDirect.reachable && !report.foreignDirect.reachable && !report.youtubeDirect.reachable) {
            return Verdict.RU_WHITELIST_ONLY
        }
        if (!report.youtubeDirect.reachable || !report.foreignDirect.reachable) {
            return Verdict.DPI_RESTRICTED
        }
        return Verdict.OPEN
    }

    /** Fast direct-ISP whitelist check (~2-4s): true when ya.ru responds directly but Cloudflare does not. */
    fun isRuWhitelistLikely(): Boolean {
        val ru = probeHttpDirect("https://ya.ru")
        if (!ru.reachable) return false
        val foreign = probeHttpDirect("https://www.cloudflare.com/cdn-cgi/trace")
        return !foreign.reachable
    }

    /** Executes all probes sequentially on the calling thread (call from Dispatchers.IO). */
    fun run(): Report {
        val ru = probeHttpDirect("https://ya.ru")
        val foreign = probeHttpDirect("https://www.cloudflare.com/cdn-cgi/trace")
        val youtube = probeHttpDirect("https://www.youtube.com/generate_204")
        val warpMasque = probeTcpDirect("162.159.198.2", 443)
        return Report(
            ruDirect = ru,
            foreignDirect = foreign,
            youtubeDirect = youtube,
            warpMasqueTcp = warpMasque,
        )
    }

    private fun probeHttpDirect(urlStr: String): ProbeOutcome {
        val startNs = System.nanoTime()
        var conn: HttpURLConnection? = null
        return try {
            conn = (URL(urlStr).openConnection(Proxy.NO_PROXY) as HttpURLConnection).apply {
                requestMethod = "HEAD"
                connectTimeout = HTTP_TIMEOUT_MS
                readTimeout = HTTP_TIMEOUT_MS
                instanceFollowRedirects = false
                setRequestProperty("User-Agent", "Mozilla/5.0")
            }
            val code = conn.responseCode
            val ms = TimeUnit.NANOSECONDS.toMillis(System.nanoTime() - startNs).coerceAtLeast(1L)
            if (code in 200..499) {
                ProbeOutcome(reachable = true, latencyMs = ms, detail = "HTTP $code")
            } else {
                ProbeOutcome(reachable = false, latencyMs = ms, detail = "HTTP $code")
            }
        } catch (e: Exception) {
            ProbeOutcome(reachable = false, detail = e.javaClass.simpleName)
        } finally {
            try {
                conn?.disconnect()
            } catch (_: Exception) {
            }
        }
    }

    private fun probeTcpDirect(host: String, port: Int): ProbeOutcome {
        val startNs = System.nanoTime()
        return try {
            Socket().use { socket ->
                socket.connect(InetSocketAddress(host, port), TCP_TIMEOUT_MS)
                val ms = TimeUnit.NANOSECONDS.toMillis(System.nanoTime() - startNs).coerceAtLeast(1L)
                ProbeOutcome(reachable = true, latencyMs = ms, detail = "TCP OK")
            }
        } catch (e: Exception) {
            ProbeOutcome(reachable = false, detail = e.javaClass.simpleName)
        }
    }
}