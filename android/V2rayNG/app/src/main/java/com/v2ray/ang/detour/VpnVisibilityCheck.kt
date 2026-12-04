package com.v2ray.ang.detour

import android.content.Context
import android.content.pm.PackageManager
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.os.Build
import com.v2ray.ang.AppConfig
import com.v2ray.ang.handler.SettingsManager
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.Socket

/**
 * Self-check "Can apps see my VPN?": runs the same unprivileged checks that banking,
 * government, and anti-fraud SDKs use on Android (TRANSPORT_VPN, tun/ppp/wg interfaces,
 * system HTTP proxy, open localhost SOCKS ports, and Detour's pause coverage).
 * Read-only: changes nothing in the system.
 */
object VpnVisibilityCheck {

    enum class Level { OK, INFO, WARN }

    enum class Socks5Auth { NO_AUTH, PASSWORD, NOT_SOCKS }

    data class Snapshot(
        val hasTransportVpn: Boolean,
        val vpnInterfaces: List<String>,
        val systemHttpProxy: String?,
        val openNoAuthPorts: List<Int>,
        val passwordPorts: List<Int>,
        val localProxyActive: Boolean,
        val pauseEnabled: Boolean,
        val hasUsageAccess: Boolean,
        val uncoveredBankLabels: List<String>,
        val installedSensitiveCount: Int,
        val byeDpiPort: Int = 0,
    )

    private val COMMON_PROXY_PORTS = listOf(10808, 10809, 2080, 7890)
    private val VPN_IFACE_PREFIXES = listOf("tun", "ppp", "pptp", "wg", "tap", "ipsec")

    fun isVpnInterfaceName(name: String): Boolean {
        val lower = name.lowercase()
        return VPN_IFACE_PREFIXES.any { lower.startsWith(it) }
    }

    /** Parses the 2-byte response to a SOCKS5 greeting offering no-auth (0x00) and password (0x02). */
    fun parseSocks5Greeting(reply: ByteArray): Socks5Auth {
        if (reply.size < 2 || reply[0].toInt() != 0x05) return Socks5Auth.NOT_SOCKS
        return when (reply[1].toInt() and 0xFF) {
            0x00 -> Socks5Auth.NO_AUTH
            0x02, 0xFF -> Socks5Auth.PASSWORD
            else -> Socks5Auth.NOT_SOCKS
        }
    }

    /** Probes 127.0.0.1:[port] for an open SOCKS5 listener; returns null when nothing listens there. */
    fun probeLocalPort(port: Int, timeoutMs: Int = 250): Socks5Auth? {
        if (port !in 1..65535) return null
        return try {
            Socket().use { socket ->
                socket.soTimeout = timeoutMs
                socket.connect(InetSocketAddress(AppConfig.LOOPBACK, port), timeoutMs)
                val out = socket.getOutputStream()
                out.write(byteArrayOf(0x05, 0x02, 0x00, 0x02))
                out.flush()
                val buf = ByteArray(2)
                var read = 0
                while (read < 2) {
                    val n = socket.getInputStream().read(buf, read, 2 - read)
                    if (n <= 0) break
                    read += n
                }
                if (read < 2) Socks5Auth.NOT_SOCKS else parseSocks5Greeting(buf)
            }
        } catch (_: Exception) {
            null
        }
    }

    /** Runs all checks on the calling thread (call from Dispatchers.IO). */
    fun collect(context: Context): Snapshot {
        val cm = context.getSystemService(Context.CONNECTIVITY_SERVICE) as? ConnectivityManager

        val hasTransportVpn = checkTransportVpn(cm)
        val vpnInterfaces = collectVpnInterfaces()
        val systemProxy = checkSystemProxy(cm)

        val localProxyActive = SettingsManager.isLocalProxyActive()
        val portsToProbe = buildSet {
            addAll(COMMON_PROXY_PORTS)
            if (localProxyActive) {
                add(SettingsManager.getSocksPort())
                add(SettingsManager.getHttpPort())
            }
        }
        val noAuth = mutableListOf<Int>()
        val withPass = mutableListOf<Int>()
        for (port in portsToProbe) {
            when (probeLocalPort(port)) {
                Socks5Auth.NO_AUTH -> noAuth.add(port)
                Socks5Auth.PASSWORD -> withPass.add(port)
                else -> {}
            }
        }

        val pauseEnabled = SensitiveApps.isPauseEnabled()
        val hasUsageAccess = SensitiveApps.hasUsageAccess(context)
        val selected = SensitiveApps.selected()
        val pm = context.packageManager
        val uncovered = mutableListOf<String>()
        var installedKnown = 0
        for (pkg in SensitiveApps.KNOWN_PACKAGES) {
            val label = installedLabel(pm, pkg) ?: continue
            installedKnown++
            if (pkg !in selected) {
                uncovered.add(label)
            }
        }
        uncovered.sort()

        val byeDpiPort = ByeDpiConfig.activePort().let { port ->
            if (port > 0 && probeLocalPort(port) != null) port else 0
        }

        return Snapshot(
            hasTransportVpn = hasTransportVpn,
            vpnInterfaces = vpnInterfaces,
            systemHttpProxy = systemProxy,
            openNoAuthPorts = noAuth.sorted(),
            passwordPorts = withPass.sorted(),
            localProxyActive = localProxyActive,
            pauseEnabled = pauseEnabled,
            hasUsageAccess = hasUsageAccess,
            uncoveredBankLabels = uncovered,
            installedSensitiveCount = installedKnown,
            byeDpiPort = byeDpiPort,
        )
    }

    private fun checkTransportVpn(cm: ConnectivityManager?): Boolean {
        if (cm == null) return false
        return try {
            @Suppress("DEPRECATION")
            val networks = cm.allNetworks.toMutableSet()
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) {
                cm.activeNetwork?.let { networks.add(it) }
            }
            networks.any { net ->
                cm.getNetworkCapabilities(net)?.hasTransport(NetworkCapabilities.TRANSPORT_VPN) == true
            }
        } catch (_: Exception) {
            false
        }
    }

    private fun collectVpnInterfaces(): List<String> {
        return try {
            val result = mutableListOf<String>()
            val ifaces = NetworkInterface.getNetworkInterfaces() ?: return emptyList()
            while (ifaces.hasMoreElements()) {
                val nif = ifaces.nextElement()
                if (nif.isUp && isVpnInterfaceName(nif.name)) {
                    result.add(nif.name)
                }
            }
            result.sorted()
        } catch (_: Exception) {
            emptyList()
        }
    }

    private fun checkSystemProxy(cm: ConnectivityManager?): String? {
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) {
                val p = cm?.defaultProxy
                if (p != null && !p.host.isNullOrBlank() && p.port > 0) {
                    return "${p.host}:${p.port}"
                }
            }
            val host = System.getProperty("http.proxyHost")
            val port = System.getProperty("http.proxyPort")
            if (!host.isNullOrBlank()) {
                return if (!port.isNullOrBlank()) "$host:$port" else host
            }
        } catch (_: Exception) {
        }
        return null
    }

    private fun installedLabel(pm: PackageManager, pkg: String): String? {
        return try {
            val info = pm.getApplicationInfo(pkg, 0)
            pm.getApplicationLabel(info).toString()
        } catch (_: Exception) {
            null
        }
    }

    /** Overall security status across all checks. */
    fun overallLevel(s: Snapshot): Level {
        if (s.openNoAuthPorts.isNotEmpty()) return Level.WARN
        if (!s.pauseEnabled || !s.hasUsageAccess) return Level.WARN
        if (s.uncoveredBankLabels.isNotEmpty()) return Level.WARN
        if (s.systemHttpProxy != null) return Level.WARN
        if (s.hasTransportVpn || s.vpnInterfaces.isNotEmpty() || s.passwordPorts.isNotEmpty()) return Level.INFO
        return Level.OK
    }
}
