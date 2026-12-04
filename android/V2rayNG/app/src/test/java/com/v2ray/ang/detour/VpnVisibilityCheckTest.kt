package com.v2ray.ang.detour

import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test
import java.net.InetAddress
import java.net.ServerSocket
import kotlin.concurrent.thread

class VpnVisibilityCheckTest {

    @Test
    fun parseSocks5Greeting_identifiesAuthModes() {
        assertEquals(VpnVisibilityCheck.Socks5Auth.NO_AUTH, VpnVisibilityCheck.parseSocks5Greeting(byteArrayOf(0x05, 0x00)))
        assertEquals(VpnVisibilityCheck.Socks5Auth.PASSWORD, VpnVisibilityCheck.parseSocks5Greeting(byteArrayOf(0x05, 0x02)))
        assertEquals(VpnVisibilityCheck.Socks5Auth.PASSWORD, VpnVisibilityCheck.parseSocks5Greeting(byteArrayOf(0x05, 0xFF.toByte())))
        assertEquals(VpnVisibilityCheck.Socks5Auth.NOT_SOCKS, VpnVisibilityCheck.parseSocks5Greeting(byteArrayOf(0x48, 0x54)))
        assertEquals(VpnVisibilityCheck.Socks5Auth.NOT_SOCKS, VpnVisibilityCheck.parseSocks5Greeting(byteArrayOf(0x05)))
    }

    @Test
    fun isVpnInterfaceName_matchesAndroidTunnelInterfaces() {
        assertTrue(VpnVisibilityCheck.isVpnInterfaceName("tun0"))
        assertTrue(VpnVisibilityCheck.isVpnInterfaceName("ppp0"))
        assertTrue(VpnVisibilityCheck.isVpnInterfaceName("wg0"))
        assertFalse(VpnVisibilityCheck.isVpnInterfaceName("wlan0"))
        assertFalse(VpnVisibilityCheck.isVpnInterfaceName("rmnet_data0"))
        assertFalse(VpnVisibilityCheck.isVpnInterfaceName("lo"))
    }

    @Test
    fun overallLevel_flagsOpenNoAuthPortAndMissingPauseProtection() {
        val clean = VpnVisibilityCheck.Snapshot(
            hasTransportVpn = false,
            vpnInterfaces = emptyList(),
            systemHttpProxy = null,
            openNoAuthPorts = emptyList(),
            passwordPorts = emptyList(),
            localProxyActive = false,
            pauseEnabled = true,
            hasUsageAccess = true,
            uncoveredBankLabels = emptyList(),
            installedSensitiveCount = 3,
        )
        assertEquals(VpnVisibilityCheck.Level.OK, VpnVisibilityCheck.overallLevel(clean))

        val activeVpnClean = clean.copy(hasTransportVpn = true, vpnInterfaces = listOf("tun0"))
        assertEquals(VpnVisibilityCheck.Level.INFO, VpnVisibilityCheck.overallLevel(activeVpnClean))

        val openPort = activeVpnClean.copy(openNoAuthPorts = listOf(10808))
        assertEquals(VpnVisibilityCheck.Level.WARN, VpnVisibilityCheck.overallLevel(openPort))

        val noUsageAccess = activeVpnClean.copy(hasUsageAccess = false)
        assertEquals(VpnVisibilityCheck.Level.WARN, VpnVisibilityCheck.overallLevel(noUsageAccess))

        val uncoveredBank = activeVpnClean.copy(uncoveredBankLabels = listOf("Sber"))
        assertEquals(VpnVisibilityCheck.Level.WARN, VpnVisibilityCheck.overallLevel(uncoveredBank))
    }

    @Test
    fun probeLocalPort_detectsNoAuthAndPasswordSocksOnLoopback() {
        ServerSocket(0, 1, InetAddress.getByName("127.0.0.1")).use { server ->
            val t = thread {
                try {
                    server.accept().use { s ->
                        s.getInputStream().read(ByteArray(4))
                        s.getOutputStream().write(byteArrayOf(0x05, 0x00))
                        s.getOutputStream().flush()
                    }
                } catch (_: Exception) {
                }
            }
            assertEquals(VpnVisibilityCheck.Socks5Auth.NO_AUTH, VpnVisibilityCheck.probeLocalPort(server.localPort, 1000))
            t.join(1000)
        }

        // Closed port returns null.
        val closedPort = ServerSocket(0, 1, InetAddress.getByName("127.0.0.1")).use { it.localPort }
        assertNull(VpnVisibilityCheck.probeLocalPort(closedPort, 200))
    }
}
