package com.v2ray.ang.detour

import android.annotation.SuppressLint
import com.v2ray.ang.AppConfig
import com.v2ray.ang.handler.MmkvManager
import com.v2ray.ang.util.LogUtil
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import java.io.BufferedInputStream
import java.io.InputStream
import java.io.OutputStream
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.nio.charset.StandardCharsets
import java.security.SecureRandom
import java.security.cert.X509Certificate
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicLong
import javax.net.ssl.SNIHostName
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocket
import javax.net.ssl.SSLSocketFactory
import javax.net.ssl.X509TrustManager

/**
 * Built-in local MTProto-over-WebSocket proxy for Telegram (inspired by GPL-3.0 tg-ws-proxy).
 *
 * Runs purely in Kotlin/JVM (no extra native binary), listens on 127.0.0.1:<port>, decrypts
 * Telegram's MTProto obfuscated2 handshake, and tunnels traffic to `kws{dc}.web.telegram.org/apiws`
 * via optional Cloudflare Worker, TLS SNI domain fronting (`sprinthost.ru`), direct WSS, or TCP.
 */
object TgWsProxyServer {

    const val PREF_PORT = "detour_tgproxy_port"
    const val PREF_SECRET = "detour_tgproxy_secret"
    const val PREF_FRONTING_ENABLED = "detour_tgproxy_fronting"
    const val PREF_CF_WORKER = "detour_tgproxy_cf_worker"

    private const val CONNECT_TIMEOUT_MS = 6_000
    private const val HANDSHAKE_TIMEOUT_MS = 8_000
    private const val READ_TIMEOUT_MS = 120_000

    data class Stats(
        val running: Boolean = false,
        val port: Int = TgWsProxyCrypto.DEFAULT_PORT,
        val activeConnections: Int = 0,
        val totalConnections: Long = 0L,
        val bytesUp: Long = 0L,
        val bytesDown: Long = 0L,
        val lastRoute: String = "",
        val lastError: String? = null,
    )

    private val _stats = MutableStateFlow(Stats())
    val stats: StateFlow<Stats> = _stats.asStateFlow()

    private val lock = Any()
    private var scope: CoroutineScope? = null
    private var serverSocket: ServerSocket? = null
    private val activeCount = AtomicInteger(0)
    private val totalCount = AtomicLong(0L)
    private val upBytes = AtomicLong(0L)
    private val downBytes = AtomicLong(0L)

    fun savedPort(): Int =
        MmkvManager.decodeSettingsString(PREF_PORT)?.toIntOrNull()?.takeIf { it in 1024..65535 }
            ?: TgWsProxyCrypto.DEFAULT_PORT

    fun setPort(port: Int) {
        MmkvManager.encodeSettings(PREF_PORT, port.coerceIn(1024, 65535).toString())
    }

    fun getOrCreateSecretHex(): String {
        val existing = TgWsProxyCrypto.normalizeSecretHex(MmkvManager.decodeSettingsString(PREF_SECRET))
        if (existing.isNotEmpty()) return existing
        val generated = TgWsProxyCrypto.generateRandomSecretHex()
        MmkvManager.encodeSettings(PREF_SECRET, generated)
        return generated
    }

    fun regenerateSecretHex(): String {
        val generated = TgWsProxyCrypto.generateRandomSecretHex()
        MmkvManager.encodeSettings(PREF_SECRET, generated)
        return generated
    }

    fun isFrontingEnabled(): Boolean =
        MmkvManager.decodeSettingsBool(PREF_FRONTING_ENABLED, true)

    fun setFrontingEnabled(enabled: Boolean) {
        MmkvManager.encodeSettings(PREF_FRONTING_ENABLED, enabled)
    }

    fun customWorkerDomain(): String =
        MmkvManager.decodeSettingsString(PREF_CF_WORKER)
            ?.trim()
            ?.removePrefix("https://")
            ?.removePrefix("http://")
            ?.substringBefore('/')
            .orEmpty()

    fun setCustomWorkerDomain(domain: String) {
        val clean = domain.trim()
            .removePrefix("https://")
            .removePrefix("http://")
            .substringBefore('/')
        MmkvManager.encodeSettings(PREF_CF_WORKER, clean)
    }

    fun isRunning(): Boolean = _stats.value.running

    fun start(
        port: Int = savedPort(),
        secretHex: String = getOrCreateSecretHex(),
    ): Boolean {
        synchronized(lock) {
            stopLocked()
            val secretBytes = TgWsProxyCrypto.hexToBytes(secretHex)
            if (secretBytes.size != 16) return false

            val ss = try {
                ServerSocket(port, 64, InetAddress.getByName(AppConfig.LOOPBACK))
            } catch (e: Exception) {
                LogUtil.e(AppConfig.TAG, "TgWsProxy bind 127.0.0.1:$port failed", e)
                _stats.value = Stats(running = false, port = port, lastError = e.message)
                return false
            }

            serverSocket = ss
            activeCount.set(0)
            totalCount.set(0L)
            upBytes.set(0L)
            downBytes.set(0L)

            val newScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
            scope = newScope
            _stats.value = Stats(running = true, port = port)

            newScope.launch {
                LogUtil.i(AppConfig.TAG, "TgWsProxy listening on 127.0.0.1:$port")
                while (isActive && !ss.isClosed) {
                    val client = try {
                        ss.accept()
                    } catch (_: Exception) {
                        break
                    }
                    launch {
                        handleClient(client, secretBytes)
                    }
                }
            }
            return true
        }
    }

    fun stop() {
        synchronized(lock) {
            stopLocked()
        }
    }

    private fun stopLocked() {
        runCatching { serverSocket?.close() }
        serverSocket = null
        scope?.cancel()
        scope = null
        activeCount.set(0)
        _stats.update { it.copy(running = false, activeConnections = 0) }
    }

    private fun handleClient(client: Socket, secretBytes: ByteArray) {
        val active = activeCount.incrementAndGet()
        val total = totalCount.incrementAndGet()
        _stats.update { it.copy(activeConnections = active, totalConnections = total) }

        try {
            client.tcpNoDelay = true
            client.soTimeout = HANDSHAKE_TIMEOUT_MS
            val clientIn = BufferedInputStream(client.getInputStream(), 65536)
            val clientOut = client.getOutputStream()

            val handshakeBuf = TgWsProxyCrypto.readFullyBytes(clientIn, TgWsProxyCrypto.HANDSHAKE_LEN)
                ?: return

            val parsed = TgWsProxyCrypto.parseClientHandshake(handshakeBuf, secretBytes)
                ?: return

            val relay = TgWsProxyCrypto.generateRelayInit(
                protoTagBytes = parsed.protoTagBytes,
                dc = parsed.dc,
                isMedia = parsed.isMedia,
            )

            val dcIp = TgWsProxyCrypto.resolveDcIp(parsed.dc, parsed.isTest)
                ?: TgWsProxyCrypto.DC_DEFAULT_IPS[2]!!
            val wsPath = if (parsed.isTest) TgWsProxyCrypto.WS_PATH_TEST else TgWsProxyCrypto.WS_PATH
            val wsDomains = TgWsProxyCrypto.wsDomains(parsed.dc, parsed.isMedia)
            val worker = customWorkerDomain()
            val useFronting = isFrontingEnabled()

            // Try upstream chain: CF worker -> Fronted WSS -> Direct WSS -> Direct TCP
            var upstream: UpstreamConn? = null

            if (worker.isNotEmpty() && !parsed.isTest) {
                upstream = connectWs(
                    connectHost = worker,
                    httpHost = worker,
                    sni = worker,
                    path = "/apiws?dst=$dcIp&dc=${parsed.dc}",
                    verifyCert = true,
                    routeLabel = "CF Worker",
                )
            }

            if (upstream == null && useFronting) {
                for (dom in wsDomains) {
                    upstream = connectWs(
                        connectHost = dcIp,
                        httpHost = dom,
                        sni = TgWsProxyCrypto.FRONTING_SNI,
                        path = wsPath,
                        verifyCert = false,
                        routeLabel = "WSS Fronting",
                    )
                    if (upstream != null) break
                }
            }

            if (upstream == null) {
                for (dom in wsDomains) {
                    upstream = connectWs(
                        connectHost = dcIp,
                        httpHost = dom,
                        sni = dom,
                        path = wsPath,
                        verifyCert = false,
                        routeLabel = "WSS Direct",
                    )
                    if (upstream != null) break
                }
            }

            if (upstream == null) {
                upstream = connectTcp(dcIp, 443)
            }

            val conn = upstream ?: return
            _stats.update { it.copy(lastRoute = "${conn.routeLabel} · DC${parsed.dc}", lastError = null) }

            client.soTimeout = READ_TIMEOUT_MS
            conn.socket.soTimeout = READ_TIMEOUT_MS

            try {
                if (conn.isWebSocket) {
                    TgWsProxyCrypto.writeClientWsFrame(
                        conn.outStream,
                        TgWsProxyCrypto.WS_OPCODE_BINARY,
                        relay.initPacket,
                    )
                    bridgeWebSocket(clientIn, clientOut, conn, parsed, relay)
                } else {
                    conn.outStream.write(relay.initPacket)
                    conn.outStream.flush()
                    bridgeTcp(clientIn, clientOut, conn, parsed, relay)
                }
            } finally {
                runCatching { conn.socket.close() }
            }
        } catch (_: Exception) {
            // Normal disconnect / timeout
        } finally {
            runCatching { client.close() }
            val remaining = activeCount.decrementAndGet().coerceAtLeast(0)
            _stats.update {
                it.copy(
                    activeConnections = remaining,
                    bytesUp = upBytes.get(),
                    bytesDown = downBytes.get(),
                )
            }
        }
    }

    private data class UpstreamConn(
        val socket: Socket,
        val inStream: InputStream,
        val outStream: OutputStream,
        val isWebSocket: Boolean,
        val routeLabel: String,
    )

    private fun connectWs(
        connectHost: String,
        httpHost: String,
        sni: String,
        path: String,
        verifyCert: Boolean,
        routeLabel: String,
    ): UpstreamConn? {
        var sslSocket: SSLSocket? = null
        return try {
            val factory = if (verifyCert) {
                SSLSocketFactory.getDefault() as SSLSocketFactory
            } else {
                frontingSslFactory
            }
            val raw = Socket()
            raw.tcpNoDelay = true
            raw.connect(InetSocketAddress(connectHost, 443), CONNECT_TIMEOUT_MS)
            raw.soTimeout = HANDSHAKE_TIMEOUT_MS

            sslSocket = factory.createSocket(raw, sni, 443, true) as SSLSocket
            val params = sslSocket.sslParameters
            params.serverNames = listOf(SNIHostName(sni))
            sslSocket.sslParameters = params
            sslSocket.startHandshake()

            val out = sslSocket.outputStream
            out.write(TgWsProxyCrypto.buildWsUpgradeRequest(httpHost, path))
            out.flush()

            val input = BufferedInputStream(sslSocket.inputStream, 65536)
            val statusLine = readAsciiLine(input) ?: return null.also { runCatching { sslSocket.close() } }
            if (!statusLine.contains(" 101 ")) {
                runCatching { sslSocket.close() }
                return null
            }
            // Drain HTTP response headers up to blank line
            while (true) {
                val line = readAsciiLine(input) ?: break
                if (line.isEmpty()) break
            }
            UpstreamConn(sslSocket, input, out, isWebSocket = true, routeLabel = routeLabel)
        } catch (_: Exception) {
            runCatching { sslSocket?.close() }
            null
        }
    }

    private fun connectTcp(host: String, port: Int): UpstreamConn? {
        var sock: Socket? = null
        return try {
            sock = Socket()
            sock.tcpNoDelay = true
            sock.connect(InetSocketAddress(host, port), CONNECT_TIMEOUT_MS)
            UpstreamConn(
                socket = sock,
                inStream = BufferedInputStream(sock.getInputStream(), 65536),
                outStream = sock.getOutputStream(),
                isWebSocket = false,
                routeLabel = "TCP Fallback",
            )
        } catch (_: Exception) {
            runCatching { sock?.close() }
            null
        }
    }

    private fun bridgeWebSocket(
        clientIn: InputStream,
        clientOut: OutputStream,
        upstream: UpstreamConn,
        clientHs: TgWsProxyCrypto.ClientHandshake,
        relayHs: TgWsProxyCrypto.RelayHandshake,
    ) {
        val random = SecureRandom()
        val downThread = Thread({
            try {
                while (true) {
                    val frame = TgWsProxyCrypto.readWsFrame(upstream.inStream) ?: break
                    when (frame.opcode) {
                        TgWsProxyCrypto.WS_OPCODE_BINARY, TgWsProxyCrypto.WS_OPCODE_CONT -> {
                            val data = frame.payload
                            if (data.isNotEmpty()) {
                                relayHs.tgDecryptor.xorInPlace(data)
                                clientHs.clientEncryptor.xorInPlace(data)
                                clientOut.write(data)
                                clientOut.flush()
                                downBytes.addAndGet(data.size.toLong())
                            }
                        }
                        TgWsProxyCrypto.WS_OPCODE_PING -> {
                            TgWsProxyCrypto.writeClientWsFrame(
                                upstream.outStream,
                                TgWsProxyCrypto.WS_OPCODE_PONG,
                                frame.payload,
                                random = random,
                            )
                        }
                        TgWsProxyCrypto.WS_OPCODE_CLOSE -> break
                    }
                }
            } catch (_: Exception) {
            } finally {
                runCatching { clientOut.close() }
            }
        }, "tgws-down").apply {
            isDaemon = true
            start()
        }

        try {
            val buf = ByteArray(32 * 1024)
            while (true) {
                val n = clientIn.read(buf)
                if (n <= 0) break
                clientHs.clientDecryptor.xorInPlace(buf, 0, n)
                relayHs.tgEncryptor.xorInPlace(buf, 0, n)
                TgWsProxyCrypto.writeClientWsFrame(
                    upstream.outStream,
                    TgWsProxyCrypto.WS_OPCODE_BINARY,
                    buf,
                    0,
                    n,
                    random = random,
                )
                upBytes.addAndGet(n.toLong())
            }
        } catch (_: Exception) {
        } finally {
            runCatching {
                TgWsProxyCrypto.writeClientWsFrame(
                    upstream.outStream,
                    TgWsProxyCrypto.WS_OPCODE_CLOSE,
                    ByteArray(0),
                    random = random,
                )
            }
            runCatching { upstream.socket.close() }
            runCatching { downThread.join(1000L) }
        }
    }

    private fun bridgeTcp(
        clientIn: InputStream,
        clientOut: OutputStream,
        upstream: UpstreamConn,
        clientHs: TgWsProxyCrypto.ClientHandshake,
        relayHs: TgWsProxyCrypto.RelayHandshake,
    ) {
        val downThread = Thread({
            try {
                val buf = ByteArray(32 * 1024)
                while (true) {
                    val n = upstream.inStream.read(buf)
                    if (n <= 0) break
                    relayHs.tgDecryptor.xorInPlace(buf, 0, n)
                    clientHs.clientEncryptor.xorInPlace(buf, 0, n)
                    clientOut.write(buf, 0, n)
                    clientOut.flush()
                    downBytes.addAndGet(n.toLong())
                }
            } catch (_: Exception) {
            } finally {
                runCatching { clientOut.close() }
            }
        }, "tgtcp-down").apply {
            isDaemon = true
            start()
        }

        try {
            val buf = ByteArray(32 * 1024)
            while (true) {
                val n = clientIn.read(buf)
                if (n <= 0) break
                clientHs.clientDecryptor.xorInPlace(buf, 0, n)
                relayHs.tgEncryptor.xorInPlace(buf, 0, n)
                upstream.outStream.write(buf, 0, n)
                upstream.outStream.flush()
                upBytes.addAndGet(n.toLong())
            }
        } catch (_: Exception) {
        } finally {
            runCatching { upstream.socket.close() }
            runCatching { downThread.join(1000L) }
        }
    }

    private fun readAsciiLine(input: InputStream): String? {
        val sb = StringBuilder(128)
        while (sb.length < 4096) {
            val b = input.read()
            if (b < 0) return if (sb.isEmpty()) null else sb.toString()
            if (b == '\n'.code) {
                if (sb.isNotEmpty() && sb[sb.length - 1] == '\r') {
                    sb.setLength(sb.length - 1)
                }
                return sb.toString()
            }
            sb.append(b.toChar())
        }
        return sb.toString()
    }

    // Domain fronting connects by DC IP with a fronted SNI (e.g. sprinthost.ru), so cert hostname
    // intentionally differs from the Telegram DC certificate; MTProto itself is end-to-end encrypted.
    private val frontingSslFactory: SSLSocketFactory by lazy {
        @SuppressLint("CustomX509TrustManager")
        val trustAll = object : X509TrustManager {
            @SuppressLint("TrustAllX509TrustManager")
            override fun checkClientTrusted(chain: Array<X509Certificate>?, authType: String?) = Unit
            @SuppressLint("TrustAllX509TrustManager")
            override fun checkServerTrusted(chain: Array<X509Certificate>?, authType: String?) = Unit
            override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
        }
        SSLContext.getInstance("TLS").apply {
            init(null, arrayOf(trustAll), SecureRandom())
        }.socketFactory
    }
}