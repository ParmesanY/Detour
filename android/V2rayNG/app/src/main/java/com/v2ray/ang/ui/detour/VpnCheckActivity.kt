package com.v2ray.ang.ui.detour

import android.content.Intent
import android.os.Bundle
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.lifecycleScope
import com.v2ray.ang.AppConfig
import com.v2ray.ang.R
import com.v2ray.ang.detour.AutoFailover
import com.v2ray.ang.detour.BackgroundGuard
import com.v2ray.ang.detour.FailoverPicker
import com.v2ray.ang.detour.NetworkDiagnostics
import com.v2ray.ang.detour.SensitiveApps
import com.v2ray.ang.detour.VpnVisibilityCheck
import com.v2ray.ang.handler.MmkvManager
import com.v2ray.ang.ui.base.BaseComponentActivity
import com.v2ray.ang.ui.compose.AppDivider
import com.v2ray.ang.ui.compose.AppTopBar
import com.v2ray.ang.ui.compose.ItemDivider
import com.v2ray.ang.ui.compose.NavigationBarsSpacer
import com.v2ray.ang.ui.compose.verticalScrollbar
import com.v2ray.ang.util.LogUtil
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * Self-check & ISP diagnostics screen: shows the exact signals Russian banks inspect to spot a VPN,
 * plus live direct-ISP DPI / whitelist probes and one-tap fixes.
 */
class VpnCheckActivity : BaseComponentActivity() {

    private var loading by mutableStateOf(true)
    private var snapshot by mutableStateOf<VpnVisibilityCheck.Snapshot?>(null)
    private var diagLoading by mutableStateOf(false)
    private var diagReport by mutableStateOf<NetworkDiagnostics.Report?>(null)
    private var batteryExempt by mutableStateOf(true)
    private var oemFamily by mutableStateOf(BackgroundGuard.OemFamily.STANDARD)
    private var hasOemAutostart by mutableStateOf(false)
    private var alwaysOnActive by mutableStateOf(false)
    private var lockdownActive by mutableStateOf(false)
    private var whitelistServerCount by mutableStateOf(0)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        runCheck()
    }

    override fun onResume() {
        super.onResume()
        if (!loading) runCheck()
    }

    private fun runCheck() {
        loading = true
        oemFamily = BackgroundGuard.detectOem()
        batteryExempt = BackgroundGuard.isIgnoringBatteryOptimizations(applicationContext)
        hasOemAutostart = BackgroundGuard.oemAutostartIntent(applicationContext, oemFamily) != null
        alwaysOnActive = BackgroundGuard.isAlwaysOnRecorded()
        lockdownActive = BackgroundGuard.isLockdownRecorded()
        whitelistServerCount = countWhitelistFriendlyServers()
        lifecycleScope.launch {
            try {
                snapshot = withContext(Dispatchers.IO) {
                    VpnVisibilityCheck.collect(applicationContext)
                }
            } catch (e: Exception) {
                LogUtil.e(AppConfig.TAG, "Detour check: failed", e)
            } finally {
                loading = false
            }
        }
    }

    private fun requestBatteryExemption() {
        try {
            startActivity(BackgroundGuard.requestIgnoreBatteryIntent(this))
        } catch (_: Exception) {
            try {
                startActivity(BackgroundGuard.fallbackBatterySettingsIntent())
            } catch (e: Exception) {
                LogUtil.e(AppConfig.TAG, "Detour battery settings unavailable", e)
            }
        }
    }

    private fun openOemAutostart() {
        val intent = BackgroundGuard.oemAutostartIntent(this, oemFamily) ?: return
        try {
            startActivity(intent)
        } catch (e: Exception) {
            LogUtil.e(AppConfig.TAG, "Detour OEM autostart unavailable", e)
        }
    }

    private fun openVpnSettings() {
        try {
            startActivity(BackgroundGuard.vpnSettingsIntent())
        } catch (e: Exception) {
            LogUtil.e(AppConfig.TAG, "Detour VPN settings unavailable", e)
        }
    }

    private fun countWhitelistFriendlyServers(): Int {
        return try {
            val subId = MmkvManager.decodeSettingsString(AppConfig.CACHE_SUBSCRIPTION_ID, "").orEmpty()
            MmkvManager.decodeServerList(subId).count { guid ->
                val p = MmkvManager.decodeServerConfig(guid) ?: return@count false
                FailoverPicker.isWhitelistFriendly(p.server, p.host, p.sni, p.network, p.security)
            }
        } catch (_: Exception) {
            0
        }
    }

    private fun runDiagnostics() {
        if (diagLoading) return
        diagLoading = true
        lifecycleScope.launch {
            try {
                diagReport = withContext(Dispatchers.IO) {
                    NetworkDiagnostics.run()
                }
            } catch (e: Exception) {
                LogUtil.e(AppConfig.TAG, "Detour diagnostics: failed", e)
            } finally {
                diagLoading = false
            }
        }
    }

    @Composable
    override fun ScreenContent() {
        VpnCheckScreen(
            loading = loading || diagLoading,
            snapshot = snapshot,
            diagLoading = diagLoading,
            diagReport = diagReport,
            batteryExempt = batteryExempt,
            oemFamily = oemFamily,
            hasOemAutostart = hasOemAutostart,
            alwaysOnActive = alwaysOnActive,
            lockdownActive = lockdownActive,
            whitelistServerCount = whitelistServerCount,
            onBackClick = { finish() },
            onRefresh = { runCheck() },
            onRunDiagnostics = { runDiagnostics() },
            onGrantUsageAccess = {
                try {
                    startActivity(SensitiveApps.usageAccessSettingsIntent())
                } catch (e: Exception) {
                    LogUtil.e(AppConfig.TAG, "Detour check: no usage access settings screen", e)
                }
            },
            onAddKnownBanks = {
                SensitiveApps.addKnownPackages()
                runCheck()
            },
            onOpenPauseSettings = {
                startActivity(Intent(this, VpnPauseActivity::class.java))
            },
            onOpenDpiBypass = {
                startActivity(Intent(this, DpiBypassActivity::class.java))
            },
            onRequestBatteryExemption = { requestBatteryExemption() },
            onOpenOemAutostart = { openOemAutostart() },
            onOpenVpnSettings = { openVpnSettings() },
        )
    }
}

@Composable
private fun VpnCheckScreen(
    loading: Boolean,
    snapshot: VpnVisibilityCheck.Snapshot?,
    diagLoading: Boolean,
    diagReport: NetworkDiagnostics.Report?,
    batteryExempt: Boolean,
    oemFamily: BackgroundGuard.OemFamily,
    hasOemAutostart: Boolean,
    alwaysOnActive: Boolean,
    lockdownActive: Boolean,
    whitelistServerCount: Int,
    onBackClick: () -> Unit,
    onRefresh: () -> Unit,
    onRunDiagnostics: () -> Unit,
    onGrantUsageAccess: () -> Unit,
    onAddKnownBanks: () -> Unit,
    onOpenPauseSettings: () -> Unit,
    onOpenDpiBypass: () -> Unit,
    onRequestBatteryExemption: () -> Unit,
    onOpenOemAutostart: () -> Unit,
    onOpenVpnSettings: () -> Unit,
) {
    val scrollState = rememberScrollState()

    Scaffold(
        contentWindowInsets = WindowInsets(0),
        topBar = {
            AppTopBar(
                title = stringResource(R.string.detour_check_title),
                onBackClick = onBackClick,
                isLoading = loading,
                actions = {
                    IconButton(onClick = onRefresh, enabled = !loading) {
                        Icon(
                            painterResource(R.drawable.ic_refresh_24dp),
                            contentDescription = stringResource(R.string.detour_check_refresh)
                        )
                    }
                }
            )
        }
    ) { innerPadding ->
        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(innerPadding)
                .verticalScrollbar(scrollState)
                .verticalScroll(scrollState)
        ) {
            Surface(modifier = Modifier.fillMaxWidth(), color = MaterialTheme.colorScheme.surface) {
                Column(modifier = Modifier.padding(horizontal = 16.dp, vertical = 12.dp)) {
                    Text(
                        text = stringResource(R.string.detour_check_subtitle),
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                    if (snapshot != null) {
                        Spacer(modifier = Modifier.height(10.dp))
                        val level = VpnVisibilityCheck.overallLevel(snapshot)
                        val verdictText = when (level) {
                            VpnVisibilityCheck.Level.OK -> stringResource(R.string.detour_check_verdict_ok)
                            VpnVisibilityCheck.Level.INFO -> stringResource(R.string.detour_check_verdict_info)
                            VpnVisibilityCheck.Level.WARN -> stringResource(R.string.detour_check_verdict_warn)
                        }
                        val verdictColor = when (level) {
                            VpnVisibilityCheck.Level.OK -> MaterialTheme.colorScheme.primary
                            VpnVisibilityCheck.Level.INFO -> MaterialTheme.colorScheme.onSurface
                            VpnVisibilityCheck.Level.WARN -> MaterialTheme.colorScheme.error
                        }
                        Text(
                            text = verdictText,
                            style = MaterialTheme.typography.titleSmall,
                            color = verdictColor
                        )
                    }
                }
            }
            AppDivider()

            if (snapshot != null) {
                // 1. Local proxy ports on 127.0.0.1
                val (portLevel, portDetail) = when {
                    snapshot.openNoAuthPorts.isNotEmpty() -> VpnVisibilityCheck.Level.WARN to
                        stringResource(R.string.detour_check_port_open, snapshot.openNoAuthPorts.joinToString(", "))
                    snapshot.passwordPorts.isNotEmpty() -> VpnVisibilityCheck.Level.INFO to
                        stringResource(R.string.detour_check_port_password, snapshot.passwordPorts.joinToString(", "))
                    snapshot.byeDpiPort > 0 -> VpnVisibilityCheck.Level.INFO to
                        stringResource(R.string.detour_check_port_byedpi, snapshot.byeDpiPort)
                    else -> VpnVisibilityCheck.Level.OK to
                        stringResource(R.string.detour_check_port_closed)
                }
                CheckRow(
                    level = portLevel,
                    title = stringResource(R.string.detour_check_port_title),
                    detail = portDetail,
                )
                ItemDivider()

                // 2. TRANSPORT_VPN
                CheckRow(
                    level = if (snapshot.hasTransportVpn) VpnVisibilityCheck.Level.INFO else VpnVisibilityCheck.Level.OK,
                    title = stringResource(R.string.detour_check_transport_title),
                    detail = stringResource(
                        if (snapshot.hasTransportVpn) R.string.detour_check_transport_yes
                        else R.string.detour_check_transport_no
                    ),
                )
                ItemDivider()

                // 3. Tunnel interfaces
                CheckRow(
                    level = if (snapshot.vpnInterfaces.isNotEmpty()) VpnVisibilityCheck.Level.INFO else VpnVisibilityCheck.Level.OK,
                    title = stringResource(R.string.detour_check_iface_title),
                    detail = if (snapshot.vpnInterfaces.isNotEmpty()) {
                        stringResource(R.string.detour_check_iface_yes, snapshot.vpnInterfaces.joinToString(", "))
                    } else {
                        stringResource(R.string.detour_check_iface_no)
                    },
                )
                ItemDivider()

                // 4. System HTTP proxy
                val httpProxy = snapshot.systemHttpProxy
                CheckRow(
                    level = if (httpProxy != null) VpnVisibilityCheck.Level.WARN else VpnVisibilityCheck.Level.OK,
                    title = stringResource(R.string.detour_check_http_proxy_title),
                    detail = if (httpProxy != null) {
                        stringResource(R.string.detour_check_http_proxy_yes, httpProxy)
                    } else {
                        stringResource(R.string.detour_check_http_proxy_no)
                    },
                )
                ItemDivider()

                // 5. VPN pause protection for banks & government apps
                val (pauseLevel, pauseDetail) = when {
                    !snapshot.pauseEnabled -> VpnVisibilityCheck.Level.WARN to
                        stringResource(R.string.detour_check_pause_off)
                    !snapshot.hasUsageAccess -> VpnVisibilityCheck.Level.WARN to
                        stringResource(R.string.detour_check_pause_no_access)
                    snapshot.uncoveredBankLabels.isNotEmpty() -> VpnVisibilityCheck.Level.WARN to
                        stringResource(R.string.detour_check_pause_uncovered, snapshot.uncoveredBankLabels.joinToString(", "))
                    else -> VpnVisibilityCheck.Level.OK to
                        stringResource(R.string.detour_check_pause_ok, snapshot.installedSensitiveCount)
                }
                CheckRow(
                    level = pauseLevel,
                    title = stringResource(R.string.detour_check_pause_title),
                    detail = pauseDetail,
                )
                ItemDivider()

                // 6. Auto-failover status & last switch event
                val failoverOn = AutoFailover.isEnabled()
                val lastSwitch = AutoFailover.lastEvent()
                val failoverDetail = when {
                    !failoverOn -> stringResource(R.string.detour_check_failover_off)
                    lastSwitch != null -> {
                        val reasonLabel = if (lastSwitch.reason == "freeze") {
                            stringResource(R.string.detour_check_failover_reason_freeze)
                        } else {
                            stringResource(R.string.detour_check_failover_reason_timeout)
                        }
                        stringResource(R.string.detour_check_failover_last, lastSwitch.targetName, reasonLabel)
                    }
                    else -> stringResource(R.string.detour_check_failover_ready)
                }
                CheckRow(
                    level = if (failoverOn) VpnVisibilityCheck.Level.OK else VpnVisibilityCheck.Level.INFO,
                    title = stringResource(R.string.detour_failover_title),
                    detail = failoverDetail,
                )
                ItemDivider()

                // Action buttons for visibility checks
                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(horizontal = 16.dp, vertical = 14.dp),
                    verticalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    if (snapshot.pauseEnabled && !snapshot.hasUsageAccess) {
                        Button(onClick = onGrantUsageAccess, modifier = Modifier.fillMaxWidth()) {
                            Text(stringResource(R.string.detour_pause_access_grant))
                        }
                    }
                    if (snapshot.uncoveredBankLabels.isNotEmpty()) {
                        Button(onClick = onAddKnownBanks, modifier = Modifier.fillMaxWidth()) {
                            Text(stringResource(R.string.detour_check_add_banks))
                        }
                    }
                    OutlinedButton(onClick = onOpenPauseSettings, modifier = Modifier.fillMaxWidth()) {
                        Text(stringResource(R.string.detour_check_open_pause))
                    }
                }
            }

            // Background stability / HyperOS & One UI Battery Guard section
            AppDivider()
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 16.dp, vertical = 14.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                Text(
                    text = stringResource(R.string.detour_bg_section_title),
                    style = MaterialTheme.typography.titleMedium,
                )
            }
            CheckRow(
                level = if (batteryExempt) VpnVisibilityCheck.Level.OK else VpnVisibilityCheck.Level.WARN,
                title = stringResource(R.string.detour_bg_battery_title),
                detail = stringResource(
                    if (batteryExempt) R.string.detour_bg_battery_ok
                    else R.string.detour_bg_battery_warn
                ),
            )
            val oemTipRes = when (oemFamily) {
                BackgroundGuard.OemFamily.XIAOMI -> R.string.detour_bg_tip_xiaomi
                BackgroundGuard.OemFamily.SAMSUNG -> R.string.detour_bg_tip_samsung
                BackgroundGuard.OemFamily.HUAWEI_HONOR -> R.string.detour_bg_tip_huawei
                BackgroundGuard.OemFamily.BBK_COLOROS -> R.string.detour_bg_tip_bbk
                BackgroundGuard.OemFamily.STANDARD -> null
            }
            if (oemTipRes != null) {
                ItemDivider()
                CheckRow(
                    level = VpnVisibilityCheck.Level.INFO,
                    title = stringResource(R.string.detour_bg_oem_title),
                    detail = stringResource(oemTipRes),
                )
            }
            ItemDivider()
            val (alwaysOnLevel, alwaysOnDetail) = when {
                lockdownActive -> VpnVisibilityCheck.Level.INFO to stringResource(R.string.detour_alwayson_lockdown)
                alwaysOnActive -> VpnVisibilityCheck.Level.OK to stringResource(R.string.detour_alwayson_on)
                else -> VpnVisibilityCheck.Level.INFO to stringResource(R.string.detour_alwayson_off)
            }
            CheckRow(
                level = alwaysOnLevel,
                title = stringResource(R.string.detour_alwayson_title),
                detail = alwaysOnDetail,
            )
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 16.dp, vertical = 10.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                if (!batteryExempt) {
                    Button(onClick = onRequestBatteryExemption, modifier = Modifier.fillMaxWidth()) {
                        Text(stringResource(R.string.detour_bg_allow_button))
                    }
                }
                if (hasOemAutostart) {
                    OutlinedButton(onClick = onOpenOemAutostart, modifier = Modifier.fillMaxWidth()) {
                        Text(stringResource(R.string.detour_bg_autostart_button))
                    }
                }
                OutlinedButton(onClick = onOpenVpnSettings, modifier = Modifier.fillMaxWidth()) {
                    Text(stringResource(R.string.detour_alwayson_open_btn))
                }
            }

            // Network / ISP DPI Diagnostics section
            AppDivider()
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 16.dp, vertical = 14.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                Text(
                    text = stringResource(R.string.detour_diag_section_title),
                    style = MaterialTheme.typography.titleMedium,
                )
                Text(
                    text = stringResource(R.string.detour_diag_section_summary),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
                Button(
                    onClick = onRunDiagnostics,
                    enabled = !diagLoading,
                    modifier = Modifier.fillMaxWidth(),
                ) {
                    Text(
                        stringResource(
                            if (diagLoading) R.string.detour_diag_running
                            else R.string.detour_diag_run
                        )
                    )
                }
            }

            if (diagReport != null) {
                val verdict = NetworkDiagnostics.classify(diagReport)
                val (verdictLevel, verdictMsg) = when (verdict) {
                    NetworkDiagnostics.Verdict.OPEN -> VpnVisibilityCheck.Level.OK to
                        stringResource(R.string.detour_diag_verdict_open)
                    NetworkDiagnostics.Verdict.DPI_RESTRICTED -> VpnVisibilityCheck.Level.WARN to
                        stringResource(R.string.detour_diag_verdict_dpi)
                    NetworkDiagnostics.Verdict.RU_WHITELIST_ONLY -> VpnVisibilityCheck.Level.WARN to
                        stringResource(R.string.detour_diag_verdict_whitelist)
                    NetworkDiagnostics.Verdict.NO_INTERNET -> VpnVisibilityCheck.Level.WARN to
                        stringResource(R.string.detour_diag_verdict_offline)
                }
                CheckRow(
                    level = verdictLevel,
                    title = stringResource(R.string.detour_diag_verdict_title),
                    detail = verdictMsg,
                )
                ItemDivider()
                DiagProbeRow(stringResource(R.string.detour_diag_probe_ru), diagReport.ruDirect)
                ItemDivider()
                DiagProbeRow(stringResource(R.string.detour_diag_probe_foreign), diagReport.foreignDirect)
                ItemDivider()
                DiagProbeRow(stringResource(R.string.detour_diag_probe_youtube), diagReport.youtubeDirect)
                ItemDivider()
                DiagProbeRow(stringResource(R.string.detour_diag_probe_warp), diagReport.warpMasqueTcp)
                ItemDivider()

                if (verdict == NetworkDiagnostics.Verdict.RU_WHITELIST_ONLY) {
                    CheckRow(
                        level = if (whitelistServerCount > 0) VpnVisibilityCheck.Level.OK else VpnVisibilityCheck.Level.WARN,
                        title = stringResource(R.string.detour_diag_whitelist_servers_title),
                        detail = if (whitelistServerCount > 0) {
                            stringResource(R.string.detour_diag_whitelist_servers_found, whitelistServerCount)
                        } else {
                            stringResource(R.string.detour_diag_whitelist_servers_none)
                        },
                    )
                    ItemDivider()
                }
                if (verdict == NetworkDiagnostics.Verdict.DPI_RESTRICTED || verdict == NetworkDiagnostics.Verdict.RU_WHITELIST_ONLY) {
                    Column(
                        modifier = Modifier
                            .fillMaxWidth()
                            .padding(horizontal = 16.dp, vertical = 12.dp),
                    ) {
                        OutlinedButton(onClick = onOpenDpiBypass, modifier = Modifier.fillMaxWidth()) {
                            Text(stringResource(R.string.detour_diag_open_dpi))
                        }
                    }
                }
            }

            NavigationBarsSpacer()
        }
    }
}

@Composable
private fun DiagProbeRow(title: String, outcome: NetworkDiagnostics.ProbeOutcome) {
    val detail = if (outcome.reachable) {
        stringResource(R.string.detour_diag_ok_ms, outcome.latencyMs, outcome.detail)
    } else {
        stringResource(R.string.detour_diag_fail, outcome.detail)
    }
    CheckRow(
        level = if (outcome.reachable) VpnVisibilityCheck.Level.OK else VpnVisibilityCheck.Level.WARN,
        title = title,
        detail = detail,
    )
}

@Composable
private fun CheckRow(
    level: VpnVisibilityCheck.Level,
    title: String,
    detail: String,
) {
    val (badge, badgeColor) = when (level) {
        VpnVisibilityCheck.Level.OK -> stringResource(R.string.detour_check_badge_ok) to MaterialTheme.colorScheme.primary
        VpnVisibilityCheck.Level.INFO -> stringResource(R.string.detour_check_badge_info) to MaterialTheme.colorScheme.onSurfaceVariant
        VpnVisibilityCheck.Level.WARN -> stringResource(R.string.detour_check_badge_warn) to MaterialTheme.colorScheme.error
    }
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = 16.dp, vertical = 12.dp)
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(
                text = badge,
                style = MaterialTheme.typography.labelMedium,
                color = badgeColor
            )
            Spacer(modifier = Modifier.width(10.dp))
            Text(
                text = title,
                style = MaterialTheme.typography.titleSmall,
                color = MaterialTheme.colorScheme.onSurface
            )
        }
        Spacer(modifier = Modifier.height(4.dp))
        Text(
            text = detail,
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
    }
}