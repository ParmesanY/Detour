package com.v2ray.ang.detour

import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Test

class NetworkDiagnosticsTest {

    private val ok = NetworkDiagnostics.ProbeOutcome(reachable = true, latencyMs = 45, detail = "HTTP 204")
    private val fail = NetworkDiagnostics.ProbeOutcome(reachable = false, detail = "SocketTimeoutException")

    @Test
    fun classifiesOfflineWhenAllDirectProbesFail() {
        val report = NetworkDiagnostics.Report(ruDirect = fail, foreignDirect = fail, youtubeDirect = fail, warpMasqueTcp = fail)
        assertEquals(NetworkDiagnostics.Verdict.NO_INTERNET, NetworkDiagnostics.classify(report))
    }

    @Test
    fun classifiesWhitelistWhenOnlyRussianSiteResponds() {
        val report = NetworkDiagnostics.Report(ruDirect = ok, foreignDirect = fail, youtubeDirect = fail, warpMasqueTcp = fail)
        assertEquals(NetworkDiagnostics.Verdict.RU_WHITELIST_ONLY, NetworkDiagnostics.classify(report))
    }

    @Test
    fun classifiesDpiRestrictedWhenForeignWorksButYoutubeBlocked() {
        val report = NetworkDiagnostics.Report(ruDirect = ok, foreignDirect = ok, youtubeDirect = fail, warpMasqueTcp = ok)
        assertEquals(NetworkDiagnostics.Verdict.DPI_RESTRICTED, NetworkDiagnostics.classify(report))
    }

    @Test
    fun classifiesOpenWhenAllDirectProbesReachable() {
        val report = NetworkDiagnostics.Report(ruDirect = ok, foreignDirect = ok, youtubeDirect = ok, warpMasqueTcp = ok)
        assertEquals(NetworkDiagnostics.Verdict.OPEN, NetworkDiagnostics.classify(report))
    }
}