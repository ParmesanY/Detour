package com.v2ray.ang.detour

import android.content.Context
import com.v2ray.ang.AppConfig
import com.v2ray.ang.util.LogUtil
import java.io.File
import java.net.HttpURLConnection
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Proxy
import java.net.ServerSocket
import java.net.Socket
import java.net.URL
import java.util.concurrent.TimeUnit

/**
 * Manages the bundled native ByeDPI (`libciadpi.so`) process without root.
 *
 * Because Detour excludes its own UID from Android's VpnService TUN interface, child processes
 * spawned by Detour inherit that UID and talk directly over the physical network without looping
 * back into the VPN tunnel.
 */
object ByeDpiManager {

    private const val BINARY_NAME = "libciadpi.so"
    private const val READY_WAIT_MS = 1500L
    private const val READY_POLL_MS = 50L
    private const val PROBE_TIMEOUT_MS = 4500

    private val lock = Any()
    @Volatile
    private var activeProcess: Process? = null
    @Volatile
    private var activePortValue: Int = 0

    data class ProbeResult(
        val ok: Boolean,
        val latencyMs: Long = -1L,
        val statusCode: Int = 0,
        val error: String? = null,
    )

    val DEFAULT_PROBE_URLS = listOf(
        "https://www.youtube.com/generate_204",
        "https://discord.com/api/v10/gateway",
    )

    fun binaryFile(context: Context): File =
        File(context.applicationInfo.nativeLibraryDir, BINARY_NAME)

    fun isBinaryAvailable(context: Context): Boolean {
        val file = binaryFile(context)
        return file.exists() && file.canExecute()
    }

    fun currentPort(): Int = activePortValue

    fun isRunning(): Boolean {
        val proc = activeProcess ?: return false
        return proc.isAlive && activePortValue > 0
    }

    /**
     * Starts `libciadpi.so` on a fresh random loopback port. Returns the port (>0) on success,
     * or -1 if the binary is unavailable or failed to listen.
     */
    fun start(context: Context, rawArgs: String = ByeDpiConfig.effectiveArgs()): Int {
        synchronized(lock) {
            stopLocked()
            val binary = binaryFile(context)
            if (!binary.exists() || !binary.canExecute()) {
                LogUtil.w(AppConfig.TAG, "ByeDPI binary unavailable: ${binary.absolutePath}")
                return -1
            }

            val port = allocateEphemeralPort()
            if (port <= 0) {
                LogUtil.e(AppConfig.TAG, "ByeDPI: failed to allocate loopback port")
                return -1
            }

            val cmd = listOf(binary.absolutePath) + ByeDpiConfig.buildCommandArgs(port, rawArgs)
            return try {
                val proc = ProcessBuilder(cmd)
                    .redirectErrorStream(true)
                    .start()
                drainOutputAsync(proc, "byedpi-daemon")

                if (!waitUntilListening(port, proc)) {
                    LogUtil.e(AppConfig.TAG, "ByeDPI failed to listen on 127.0.0.1:$port")
                    destroyProcess(proc)
                    return -1
                }

                activeProcess = proc
                activePortValue = port
                ByeDpiConfig.setActivePort(port)
                LogUtil.i(AppConfig.TAG, "ByeDPI started on 127.0.0.1:$port")
                port
            } catch (e: Exception) {
                LogUtil.e(AppConfig.TAG, "ByeDPI start error: ${e.message}", e)
                ByeDpiConfig.setActivePort(0)
                -1
            }
        }
    }

    fun stop() {
        synchronized(lock) {
            stopLocked()
        }
    }

    private fun stopLocked() {
        val proc = activeProcess
        activeProcess = null
        activePortValue = 0
        ByeDpiConfig.setActivePort(0)
        if (proc != null) {
            destroyProcess(proc)
            LogUtil.i(AppConfig.TAG, "ByeDPI stopped")
        }
    }

    /**
     * Tests a ByeDPI strategy in an isolated temporary process on its own ephemeral port.
     * Safe to call from UI (on Dispatchers.IO) even while the main VPN service is running.
     */
    fun probeStrategy(
        context: Context,
        strategyArgs: String,
        testUrls: List<String> = DEFAULT_PROBE_URLS,
    ): ProbeResult {
        val binary = binaryFile(context)
        if (!binary.exists() || !binary.canExecute()) {
            return ProbeResult(ok = false, error = "binary missing")
        }
        val port = allocateEphemeralPort()
        if (port <= 0) {
            return ProbeResult(ok = false, error = "no free port")
        }

        var proc: Process? = null
        return try {
            val cmd = listOf(binary.absolutePath) + ByeDpiConfig.buildCommandArgs(port, strategyArgs)
            proc = ProcessBuilder(cmd)
                .redirectErrorStream(true)
                .start()
            drainOutputAsync(proc, "byedpi-probe")

            if (!waitUntilListening(port, proc)) {
                return ProbeResult(ok = false, error = "start failed")
            }

            val proxy = Proxy(Proxy.Type.SOCKS, InetSocketAddress(AppConfig.LOOPBACK, port))
            var lastError: String? = null
            for (urlStr in testUrls) {
                val startNs = System.nanoTime()
                var conn: HttpURLConnection? = null
                try {
                    conn = (URL(urlStr).openConnection(proxy) as HttpURLConnection).apply {
                        requestMethod = "HEAD"
                        connectTimeout = PROBE_TIMEOUT_MS
                        readTimeout = PROBE_TIMEOUT_MS
                        instanceFollowRedirects = false
                        setRequestProperty("User-Agent", "Mozilla/5.0")
                    }
                    val code = conn.responseCode
                    val ms = TimeUnit.NANOSECONDS.toMillis(System.nanoTime() - startNs).coerceAtLeast(1L)
                    if (code in 200..399) {
                        return ProbeResult(ok = true, latencyMs = ms, statusCode = code)
                    }
                    lastError = "HTTP $code"
                } catch (e: Exception) {
                    lastError = e.javaClass.simpleName
                } finally {
                    try {
                        conn?.disconnect()
                    } catch (_: Exception) {
                    }
                }
            }
            ProbeResult(ok = false, error = lastError ?: "timeout")
        } catch (e: Exception) {
            ProbeResult(ok = false, error = e.message ?: e.javaClass.simpleName)
        } finally {
            if (proc != null) destroyProcess(proc)
        }
    }

    private fun allocateEphemeralPort(): Int {
        return try {
            ServerSocket(0, 1, InetAddress.getByName(AppConfig.LOOPBACK)).use { it.localPort }
        } catch (_: Exception) {
            -1
        }
    }

    private fun waitUntilListening(port: Int, proc: Process): Boolean {
        val deadline = System.currentTimeMillis() + READY_WAIT_MS
        while (System.currentTimeMillis() < deadline) {
            if (!proc.isAlive) return false
            try {
                Socket().use { s ->
                    s.connect(InetSocketAddress(AppConfig.LOOPBACK, port), 150)
                    return true
                }
            } catch (_: Exception) {
                try {
                    Thread.sleep(READY_POLL_MS)
                } catch (_: InterruptedException) {
                    Thread.currentThread().interrupt()
                    return false
                }
            }
        }
        return false
    }

    private fun drainOutputAsync(proc: Process, threadName: String) {
        Thread({
            try {
                proc.inputStream.bufferedReader().use { reader ->
                    while (reader.readLine() != null) {
                        // Drain stdout/stderr so the native process never blocks on a full pipe.
                    }
                }
            } catch (_: Exception) {
            }
        }, threadName).apply {
            isDaemon = true
            start()
        }
    }

    private fun destroyProcess(proc: Process) {
        try {
            proc.destroy()
            if (!proc.waitFor(300, TimeUnit.MILLISECONDS)) {
                proc.destroyForcibly()
            }
        } catch (_: Exception) {
            try {
                proc.destroyForcibly()
            } catch (_: Exception) {
            }
        }
    }
}