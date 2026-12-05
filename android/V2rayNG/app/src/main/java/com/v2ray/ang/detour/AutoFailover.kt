package com.v2ray.ang.detour

import android.content.Context
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.os.Build
import android.os.PowerManager
import com.v2ray.ang.AppConfig
import com.v2ray.ang.enums.EConfigType
import com.v2ray.ang.handler.MmkvManager
import com.v2ray.ang.handler.SettingsManager
import com.v2ray.ang.util.LogUtil
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch

/**
 * Automatic server failover in the :daemon process.
 *
 * Probes connectivity directly through the running Xray core (no local SOCKS port needed).
 * Every [BULK_EVERY] ticks also probes a 64 KB download URL to catch TSPU connection freezes.
 * After [FAILURES_TO_SWITCH] failures in a row — and only while the phone itself has an active
 * underlying internet connection — switches in place to the next best server in the same
 * subscription via [FailoverPicker].
 */
class AutoFailover(
    private val context: Context,
    private val isCoreRunning: () -> Boolean,
    private val measureUrl: (String) -> Long,
    private val onSwitchServer: (guid: String, remarks: String) -> Boolean,
) {
    companion object {
        const val PREF_AUTO_FAILOVER = "detour_auto_failover"
        private const val PREF_LAST_TARGET = "detour_failover_last_target"
        private const val PREF_LAST_REASON = "detour_failover_last_reason"
        private const val PREF_LAST_TIME = "detour_failover_last_time"

        data class LastEvent(
            val targetName: String,
            val reason: String,
            val timestampMs: Long,
        )

        fun lastEvent(): LastEvent? {
            val target = MmkvManager.decodeSettingsString(PREF_LAST_TARGET)?.takeIf { it.isNotBlank() } ?: return null
            val reason = MmkvManager.decodeSettingsString(PREF_LAST_REASON) ?: "timeout"
            val ts = MmkvManager.decodeSettingsString(PREF_LAST_TIME)?.toLongOrNull() ?: 0L
            return LastEvent(target, reason, ts)
        }

        private fun recordLastEvent(targetName: String, reason: String, timestampMs: Long) {
            MmkvManager.encodeSettings(PREF_LAST_TARGET, targetName)
            MmkvManager.encodeSettings(PREF_LAST_REASON, reason)
            MmkvManager.encodeSettings(PREF_LAST_TIME, timestampMs.toString())
        }

        private const val INTERVAL_ACTIVE_MS = 30_000L
        private const val INTERVAL_SCREEN_OFF_MS = 120_000L
        private const val GRACE_MS = 45_000L
        private const val WINDOW_MS = 10 * 60 * 1000L
        private const val FAILURES_TO_SWITCH = 2
        private const val MAX_SWITCHES_PER_WINDOW = 5
        private const val BULK_EVERY = 6
        private const val BULK_PROBE_URL = "https://speed.cloudflare.com/__down?bytes=65536"

        fun isEnabled(): Boolean = MmkvManager.decodeSettingsBool(PREF_AUTO_FAILOVER, true)

        fun setEnabled(enabled: Boolean) {
            MmkvManager.encodeSettings(PREF_AUTO_FAILOVER, enabled)
        }
    }

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private var job: Job? = null
    private val power = context.getSystemService(Context.POWER_SERVICE) as? PowerManager
    private val connectivity = context.getSystemService(Context.CONNECTIVITY_SERVICE) as? ConnectivityManager

    @Volatile
    private var paused = false

    @Volatile
    private var quietUntil = 0L

    private var failures = 0
    private var ticks = 0
    private var frozenEpisode = false
    private var lastUdpFailureAt = 0L
    private val tried = mutableMapOf<String, Long>()
    private val switches = mutableListOf<Long>()

    @Synchronized
    fun start() {
        stop()
        if (!isEnabled()) return
        notifyReloaded()
        job = scope.launch {
            while (isActive) {
                val sleepMs = if (power?.isInteractive != false) INTERVAL_ACTIVE_MS else INTERVAL_SCREEN_OFF_MS
                delay(sleepMs)
                try {
                    tick()
                } catch (e: Exception) {
                    LogUtil.e(AppConfig.TAG, "Detour failover: tick error", e)
                }
            }
        }
    }

    @Synchronized
    fun stop() {
        job?.cancel()
        job = null
        failures = 0
        frozenEpisode = false
    }

    fun setPaused(isPaused: Boolean) {
        paused = isPaused
        if (!isPaused) {
            notifyReloaded()
        }
    }

    fun notifyReloaded() {
        failures = 0
        frozenEpisode = false
        quietUntil = System.currentTimeMillis() + GRACE_MS
    }

    private fun tick() {
        if (!isEnabled() || paused || !isCoreRunning()) return
        val now = System.currentTimeMillis()
        if (now < quietUntil) return
        val currentGuid = MmkvManager.getSelectServer() ?: return

        var alive = probeSmall()
        if (alive && (++ticks % BULK_EVERY == 0 || failures > 0)) {
            if (!probeBulk()) {
                alive = false
                frozenEpisode = true
                LogUtil.w(AppConfig.TAG, "Detour failover: bulk probe stalled (possible freeze)")
            }
        }

        if (alive) {
            failures = 0
            frozenEpisode = false
            return
        }

        failures++
        LogUtil.w(AppConfig.TAG, "Detour failover: probe failed ($failures/$FAILURES_TO_SWITCH)")
        if (failures < FAILURES_TO_SWITCH) return

        if (!hasUnderlyingInternet()) {
            LogUtil.i(AppConfig.TAG, "Detour failover: no underlying internet, not switching")
            failures = 0
            return
        }

        val current = MmkvManager.decodeServerConfig(currentGuid) ?: return
        val currentIsUdp = FailoverPicker.isUdp(current.configType)
        if (currentIsUdp) {
            lastUdpFailureAt = now
        }

        switches.removeAll { now - it > WINDOW_MS }
        tried.entries.removeAll { now - it.value > WINDOW_MS }
        if (switches.size >= MAX_SWITCHES_PER_WINDOW) {
            LogUtil.w(AppConfig.TAG, "Detour failover: rate limit reached ($MAX_SWITCHES_PER_WINDOW switches in 10 min)")
            quietUntil = now + WINDOW_MS
            failures = 0
            return
        }

        tried[currentGuid] = now
        val groupGuids = MmkvManager.decodeServerList(current.subscriptionId)
        val currentHost = current.server?.takeIf { it.isNotBlank() }
        val currentCountry = FailoverPicker.extractCountry(current.remarks)

        val candidates = groupGuids.mapIndexedNotNull { idx, guid ->
            val profile = MmkvManager.decodeServerConfig(guid) ?: return@mapIndexedNotNull null
            if (profile.configType == EConfigType.POLICYGROUP) return@mapIndexedNotNull null
            val delayMs = MmkvManager.decodeServerAffiliationInfo(guid)?.testDelayMillis ?: 0L
            FailoverPicker.Candidate(
                guid = guid,
                delayMillis = delayMs,
                order = idx,
                country = FailoverPicker.extractCountry(profile.remarks),
                sameHost = currentHost != null && currentHost.equals(profile.server, ignoreCase = true),
                transportPrior = FailoverPicker.transportPrior(profile.configType, profile.network, profile.security),
                isUdp = FailoverPicker.isUdp(profile.configType),
                whitelistFriendly = FailoverPicker.isWhitelistFriendly(
                    server = profile.server,
                    host = profile.host,
                    sni = profile.sni,
                    network = profile.network,
                    security = profile.security,
                ),
            )
        }

        val preferWhitelist = NetworkDiagnostics.isRuWhitelistLikely()
        val preferUdp = frozenEpisode && !currentIsUdp && (now - lastUdpFailureAt > WINDOW_MS)
        val nextGuid = FailoverPicker.pickNext(
            candidates = candidates,
            currentGuid = currentGuid,
            recentlyTried = tried.keys,
            currentCountry = currentCountry,
            preferUdp = preferUdp,
            preferWhitelist = preferWhitelist,
        )
        if (nextGuid == null) {
            LogUtil.w(AppConfig.TAG, "Detour failover: no other server available in subscription")
            quietUntil = now + WINDOW_MS
            failures = 0
            return
        }

        val nextRemarks = MmkvManager.decodeServerConfig(nextGuid)?.remarks.orEmpty()
        val reason = if (frozenEpisode) "freeze" else "timeout"
        LogUtil.i(AppConfig.TAG, "Detour failover: switching to $nextRemarks (reason=$reason, preferUdp=$preferUdp)")
        switches.add(now)
        failures = 0
        frozenEpisode = false
        quietUntil = now + GRACE_MS

        MmkvManager.setSelectServer(nextGuid)
        recordLastEvent(nextRemarks.ifBlank { nextGuid }, reason, now)
        if (!onSwitchServer(nextGuid, nextRemarks)) {
            LogUtil.w(AppConfig.TAG, "Detour failover: reload failed after switching to $nextRemarks")
        }
    }

    private fun probeSmall(): Boolean {
        val primary = safeMeasure(SettingsManager.getDelayTestUrl())
        if (primary >= 0L) return true
        return safeMeasure(SettingsManager.getDelayTestUrl(true)) >= 0L
    }

    private fun probeBulk(): Boolean = safeMeasure(BULK_PROBE_URL) >= 0L

    private fun safeMeasure(url: String): Long {
        return try {
            measureUrl(url)
        } catch (_: Exception) {
            -1L
        }
    }

    private fun hasUnderlyingInternet(): Boolean {
        val cm = connectivity ?: return true
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.M) return true
        return try {
            @Suppress("DEPRECATION")
            cm.allNetworks.any { net ->
                val caps = cm.getNetworkCapabilities(net) ?: return@any false
                !caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN) &&
                    caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET) &&
                    caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED)
            }
        } catch (_: Exception) {
            true
        }
    }
}
