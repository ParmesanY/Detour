package com.v2ray.ang.detour

import android.content.Context
import com.v2ray.ang.AppConfig
import com.v2ray.ang.handler.MmkvManager
import com.v2ray.ang.util.LogUtil
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.isActive
import kotlinx.coroutines.withContext
import java.net.HttpURLConnection
import java.net.InetSocketAddress
import java.net.Proxy
import java.net.ServerSocket
import java.net.Socket
import java.net.URL
import java.util.concurrent.TimeUnit

/**
 * Multi-domain ByeDPI strategy auto-tester inspired by GPL-3.0 ByeByeDPI.
 *
 * Loads proven Russian ISP / TSPU strategies from `assets/byedpi_strategies.list`, injects the
 * user's chosen Russian white-list SNI (`{sni}`), spawns isolated temporary `libciadpi.so`
 * instances on ephemeral loopback ports, and scores each strategy across blocked endpoints.
 */
object ByeDpiStrategyTester {

    const val PREF_WHITE_SNI = "detour_byedpi_white_sni"
    private const val ASSET_FILE = "byedpi_strategies.list"
    private const val STARTUP_WAIT_MS = 1200L
    private const val PROBE_TIMEOUT_MS = 3200

    val WHITE_SNI_PRESETS: List<String> = listOf(
        "max.ru",
        "yandex.ru",
        "vk.com",
        "ozon.ru",
        "sberbank.ru",
        "gosuslugi.ru",
    )

    val TEST_ENDPOINTS: List<String> = listOf(
        "https://www.youtube.com/generate_204",
        "https://i.ytimg.com/generate_204",
        "https://discord.com/api/v10/gateway",
        "https://core.telegram.org/",
        "https://www.cloudflare.com/cdn-cgi/trace",
    )

    data class StrategyScore(
        val args: String,
        val passed: Int,
        val total: Int,
        val avgLatencyMs: Long,
    ) {
        val percent: Int get() = if (total <= 0) 0 else (passed * 100) / total
    }

    data class Progress(
        val completed: Int,
        val total: Int,
        val currentArgs: String,
        val topResults: List<StrategyScore>,
    )

    fun savedWhiteSni(): String =
        MmkvManager.decodeSettingsString(PREF_WHITE_SNI)
            ?.trim()
            ?.takeIf { it.isNotEmpty() }
            ?: WHITE_SNI_PRESETS.first()

    fun setWhiteSni(sni: String) {
        val clean = sni.trim().lowercase().takeIf { it.isNotEmpty() } ?: WHITE_SNI_PRESETS.first()
        MmkvManager.encodeSettings(PREF_WHITE_SNI, clean)
    }

    fun resolveSniTemplate(strategy: String, sni: String): String {
        val safeSni = sni.trim().ifEmpty { WHITE_SNI_PRESETS.first() }
        return strategy.replace("{sni}", safeSni).trim()
    }

    fun parseStrategyLines(rawText: String, sni: String): List<String> {
        return rawText.lines()
            .map { it.trim() }
            .filter { it.isNotEmpty() && !it.startsWith("#") }
            .map { resolveSniTemplate(it, sni) }
            .distinct()
    }

    fun rankResults(scores: List<StrategyScore>): List<StrategyScore> {
        return scores
            .filter { it.passed > 0 }
            .sortedWith(
                compareByDescending<StrategyScore> { it.passed }
                    .thenBy { if (it.avgLatencyMs > 0L) it.avgLatencyMs else Long.MAX_VALUE }
            )
    }

    fun loadBundledStrategies(context: Context, sni: String = savedWhiteSni()): List<String> {
        val assetText = runCatching {
            context.assets.open(ASSET_FILE).bufferedReader().use { it.readText() }
        }.getOrDefault("")
        val parsed = parseStrategyLines(assetText, sni)
        val builtIns = ByeDpiConfig.PRESETS.map { resolveSniTemplate(it.args, sni) }
        return (builtIns + parsed).distinct()
    }

    /**
     * Runs strategies sequentially (probing all test domains concurrently per strategy),
     * reporting live progress after every strategy. Honors coroutine cancellation immediately.
     */
    suspend fun runDeepTest(
        context: Context,
        sni: String = savedWhiteSni(),
        endpoints: List<String> = TEST_ENDPOINTS,
        onProgress: suspend (Progress) -> Unit,
    ): List<StrategyScore> = withContext(Dispatchers.IO) {
        val binary = ByeDpiManager.binaryFile(context)
        if (!binary.exists() || !binary.canExecute()) return@withContext emptyList()

        val strategies = loadBundledStrategies(context, sni)
        val results = mutableListOf<StrategyScore>()
        val total = strategies.size

        for ((index, args) in strategies.withIndex()) {
            if (!isActive) throw CancellationException()
            val score = testSingleStrategy(binary.absolutePath, args, endpoints)
            if (score.passed > 0) {
                results.add(score)
            }
            val top = rankResults(results).take(8)
            onProgress(
                Progress(
                    completed = index + 1,
                    total = total,
                    currentArgs = args,
                    topResults = top,
                )
            )
        }
        rankResults(results)
    }

    private suspend fun testSingleStrategy(
        binaryPath: String,
        strategyArgs: String,
        endpoints: List<String>,
    ): StrategyScore {
        val port = allocatePort()
        if (port <= 0) return StrategyScore(strategyArgs, 0, endpoints.size, -1L)

        var proc: Process? = null
        return try {
            val cmd = listOf(binaryPath) + ByeDpiConfig.buildCommandArgs(port, strategyArgs)
            proc = ProcessBuilder(cmd)
                .redirectErrorStream(true)
                .start()
            drainAsync(proc)

            if (!waitListening(port, proc)) {
                return StrategyScore(strategyArgs, 0, endpoints.size, -1L)
            }

            val proxy = Proxy(Proxy.Type.SOCKS, InetSocketAddress(AppConfig.LOOPBACK, port))
            val latencies = coroutineScope {
                endpoints.map { urlStr ->
                    async(Dispatchers.IO) { probeUrl(urlStr, proxy) }
                }.awaitAll()
            }
            val okTimes = latencies.filter { it > 0L }
            val avg = if (okTimes.isNotEmpty()) okTimes.sum() / okTimes.size else -1L
            StrategyScore(
                args = strategyArgs,
                passed = okTimes.size,
                total = endpoints.size,
                avgLatencyMs = avg,
            )
        } catch (ce: CancellationException) {
            throw ce
        } catch (e: Exception) {
            LogUtil.d(AppConfig.TAG, "ByeDPI strategy probe failed: ${e.message}")
            StrategyScore(strategyArgs, 0, endpoints.size, -1L)
        } finally {
            destroyQuietly(proc)
        }
    }

    private fun probeUrl(urlStr: String, proxy: Proxy): Long {
        val startNs = System.nanoTime()
        var conn: HttpURLConnection? = null
        return try {
            conn = (URL(urlStr).openConnection(proxy) as HttpURLConnection).apply {
                requestMethod = "HEAD"
                connectTimeout = PROBE_TIMEOUT_MS
                readTimeout = PROBE_TIMEOUT_MS
                instanceFollowRedirects = false
                setRequestProperty("User-Agent", "Mozilla/5.0")
            }
            val code = conn.responseCode
            if (code in 200..499) {
                TimeUnit.NANOSECONDS.toMillis(System.nanoTime() - startNs).coerceAtLeast(1L)
            } else {
                -1L
            }
        } catch (_: Exception) {
            -1L
        } finally {
            runCatching { conn?.disconnect() }
        }
    }

    private fun allocatePort(): Int = try {
        ServerSocket(0, 1, java.net.InetAddress.getByName(AppConfig.LOOPBACK)).use { it.localPort }
    } catch (_: Exception) {
        -1
    }

    private fun waitListening(port: Int, proc: Process): Boolean {
        val deadline = System.currentTimeMillis() + STARTUP_WAIT_MS
        while (System.currentTimeMillis() < deadline) {
            if (!proc.isAlive) return false
            try {
                Socket().use { s ->
                    s.connect(InetSocketAddress(AppConfig.LOOPBACK, port), 120)
                    return true
                }
            } catch (_: Exception) {
                try {
                    Thread.sleep(40L)
                } catch (_: InterruptedException) {
                    Thread.currentThread().interrupt()
                    return false
                }
            }
        }
        return false
    }

    private fun drainAsync(proc: Process) {
        Thread({
            runCatching { proc.inputStream.bufferedReader().forEachLine { } }
        }, "byedpi-tester-drain").apply {
            isDaemon = true
            start()
        }
    }

    private fun destroyQuietly(proc: Process?) {
        if (proc == null) return
        runCatching {
            proc.destroy()
            if (!proc.waitFor(250, TimeUnit.MILLISECONDS)) {
                proc.destroyForcibly()
            }
        }
    }
}