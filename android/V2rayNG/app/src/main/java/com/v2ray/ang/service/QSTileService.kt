package com.v2ray.ang.service

import android.annotation.SuppressLint
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.graphics.drawable.Icon
import android.net.VpnService
import android.os.Build
import android.os.SystemClock
import android.service.quicksettings.Tile
import android.service.quicksettings.TileService
import androidx.core.content.ContextCompat
import com.v2ray.ang.AppConfig
import com.v2ray.ang.R
import com.v2ray.ang.core.CoreServiceManager
import com.v2ray.ang.core.LauncherManager
import com.v2ray.ang.detour.ByeDpiConfig
import com.v2ray.ang.detour.ByeDpiMode
import com.v2ray.ang.detour.QuickTileLogic
import com.v2ray.ang.detour.QuickTileLogic.TileClickDecision
import com.v2ray.ang.detour.QuickTileLogic.TilePhase
import com.v2ray.ang.handler.AppLocaleManager
import com.v2ray.ang.handler.MmkvManager
import com.v2ray.ang.handler.SettingsManager
import com.v2ray.ang.ui.main.MainActivity
import com.v2ray.ang.util.LogUtil
import com.v2ray.ang.util.Utils
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import java.lang.ref.SoftReference

/**
 * Reliable Quick Settings tile running in `:daemon` alongside [CoreServiceManager].
 *
 * Uses [QuickTileLogic] to read real daemon state, debounce taps, show instant feedback,
 * stop services directly without broadcast-queue delay, handle bank pause, check VPN
 * permission, and safely launch MainActivity via PendingIntent on Android 14+.
 */
class QSTileService : TileService() {

    private val tileScope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private var watchdogJob: Job? = null
    private var mMsgReceive: BroadcastReceiver? = null

    @Volatile
    private var pendingPhase: TilePhase? = null
    @Volatile
    private var pendingSinceMs: Long = 0L
    @Volatile
    private var lastClickMs: Long = 0L

    override fun attachBaseContext(newBase: Context?) {
        super.attachBaseContext(newBase?.let(AppLocaleManager::localizedContext))
    }

    override fun onTileAdded() {
        super.onTileAdded()
        syncTileFromReality()
    }

    override fun onStartListening() {
        super.onStartListening()
        syncTileFromReality()
        registerStateReceiver()
    }

    override fun onStopListening() {
        super.onStopListening()
        unregisterStateReceiver()
        watchdogJob?.cancel()
        watchdogJob = null
    }

    override fun onDestroy() {
        unregisterStateReceiver()
        tileScope.cancel()
        super.onDestroy()
    }

    override fun onClick() {
        super.onClick()
        if (isLocked) {
            unlockAndRun { handleTileClick() }
        } else {
            handleTileClick()
        }
    }

    private fun handleTileClick() {
        val now = SystemClock.elapsedRealtime()
        val isCoreRunning = CoreServiceManager.isRunning()
        val isPaused = CoreServiceManager.pausedAppLabel != null
        val hasTarget = !MmkvManager.getSelectServer().isNullOrEmpty() || ByeDpiConfig.isStandalone()
        val needsVpnPerm = SettingsManager.isVpnMode() &&
            !SettingsManager.isRootMode() &&
            runCatching { VpnService.prepare(this) != null }.getOrDefault(false)

        val decision = QuickTileLogic.decideClick(
            isCoreRunning = isCoreRunning,
            isPaused = isPaused,
            pendingPhase = pendingPhase,
            pendingSinceMs = pendingSinceMs,
            lastClickMs = lastClickMs,
            nowMs = now,
            hasServerOrStandalone = hasTarget,
            needsVpnPermission = needsVpnPerm,
        )

        if (decision == TileClickDecision.IGNORE_BUSY) {
            return
        }
        lastClickMs = now

        when (decision) {
            TileClickDecision.START_DIRECT -> {
                beginTransition(TilePhase.CONNECTING, now)
                val started = LauncherManager.startServiceFromToggle(this)
                if (!started) {
                    clearTransition()
                    // On Android 12-16 if cold FGS start was blocked by OS, hand off cleanly to MainActivity
                    launchMainWithAutoConnect(autoConnect = true)
                }
            }

            TileClickDecision.STOP_SERVICE -> {
                beginTransition(TilePhase.DISCONNECTING, now)
                // Direct in-process stop avoids Android broadcast-queue lag on HyperOS / One UI
                val sc = CoreServiceManager.serviceControl?.get()
                if (sc != null) {
                    try {
                        sc.stopService()
                    } catch (e: Exception) {
                        LogUtil.w(AppConfig.TAG, "QSTileService direct stop fallback: ${e.message}")
                        LauncherManager.stopService(this)
                    }
                } else {
                    LauncherManager.stopService(this)
                }
            }

            TileClickDecision.REQUEST_VPN_PERMISSION -> {
                clearTransition()
                launchMainWithAutoConnect(autoConnect = true)
            }

            TileClickDecision.OPEN_APP_NO_SERVER -> {
                clearTransition()
                launchMainWithAutoConnect(autoConnect = false)
            }

            TileClickDecision.IGNORE_BUSY -> Unit
        }
    }

    private fun beginTransition(phase: TilePhase, nowMs: Long) {
        pendingPhase = phase
        pendingSinceMs = nowMs
        renderTile(phase)
        watchdogJob?.cancel()
        watchdogJob = tileScope.launch {
            delay(QuickTileLogic.TRANSITION_TIMEOUT_MS + 100L)
            clearTransition()
            syncTileFromReality()
        }
    }

    private fun clearTransition() {
        pendingPhase = null
        pendingSinceMs = 0L
        watchdogJob?.cancel()
        watchdogJob = null
    }

    internal fun onServiceBroadcast(key: Int) {
        when (key) {
            AppConfig.MSG_STATE_RUNNING,
            AppConfig.MSG_STATE_START_SUCCESS -> {
                clearTransition()
                renderTile(TilePhase.ON)
            }

            AppConfig.MSG_STATE_NOT_RUNNING,
            AppConfig.MSG_STATE_START_FAILURE,
            AppConfig.MSG_STATE_STOP_SUCCESS -> {
                clearTransition()
                val paused = CoreServiceManager.pausedAppLabel != null
                renderTile(if (paused) TilePhase.PAUSED else TilePhase.OFF)
            }
        }
    }

    private fun syncTileFromReality() {
        val now = SystemClock.elapsedRealtime()
        val phase = QuickTileLogic.resolvePhase(
            isCoreRunning = CoreServiceManager.isRunning(),
            isPaused = CoreServiceManager.pausedAppLabel != null,
            pendingPhase = pendingPhase,
            pendingSinceMs = pendingSinceMs,
            nowMs = now,
        )
        if (phase != TilePhase.CONNECTING && phase != TilePhase.DISCONNECTING) {
            pendingPhase = null
            pendingSinceMs = 0L
        }
        renderTile(phase)
    }

    private fun renderTile(phase: TilePhase) {
        val tile = qsTile ?: return
        tile.icon = Icon.createWithResource(applicationContext, R.drawable.ic_stat_name)
        val appName = getString(R.string.app_name)

        when (phase) {
            TilePhase.OFF -> {
                tile.state = Tile.STATE_INACTIVE
                tile.label = appName
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                    tile.subtitle = getString(R.string.detour_tile_off)
                }
            }

            TilePhase.CONNECTING -> {
                tile.state = Tile.STATE_ACTIVE
                tile.label = appName
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                    tile.subtitle = getString(R.string.detour_tile_connecting)
                }
            }

            TilePhase.DISCONNECTING -> {
                tile.state = Tile.STATE_INACTIVE
                tile.label = appName
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                    tile.subtitle = getString(R.string.detour_tile_disconnecting)
                }
            }

            TilePhase.PAUSED -> {
                tile.state = Tile.STATE_INACTIVE
                val pausedApp = CoreServiceManager.pausedAppLabel.orEmpty()
                tile.label = appName
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                    tile.subtitle = if (pausedApp.isNotBlank()) {
                        getString(R.string.detour_tile_paused_app, pausedApp)
                    } else {
                        getString(R.string.detour_tile_paused)
                    }
                }
            }

            TilePhase.ON -> {
                tile.state = Tile.STATE_ACTIVE
                val serverName = CoreServiceManager.getRunningServerName().ifBlank { appName }
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                    tile.label = appName
                    tile.subtitle = when (ByeDpiConfig.mode()) {
                        ByeDpiMode.STANDALONE -> getString(R.string.detour_tile_byedpi_only)
                        ByeDpiMode.SELECTIVE -> "$serverName · ByeDPI"
                        ByeDpiMode.OFF -> serverName
                    }
                } else {
                    tile.label = serverName
                }
            }
        }

        try {
            tile.updateTile()
        } catch (e: Exception) {
            LogUtil.w(AppConfig.TAG, "QSTileService: updateTile failed: ${e.message}")
        }
    }

    @SuppressLint("StartActivityAndCollapseDeprecated")
    private fun launchMainWithAutoConnect(autoConnect: Boolean) {
        val launch: () -> Unit = {
            val intent = Intent(this, MainActivity::class.java).apply {
                addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP)
                if (autoConnect) {
                    putExtra(MainActivity.EXTRA_AUTO_CONNECT, true)
                }
            }
            try {
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
                    val pi = PendingIntent.getActivity(
                        this,
                        if (autoConnect) 101 else 102,
                        intent,
                        PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
                    )
                    startActivityAndCollapse(pi)
                } else {
                    @Suppress("DEPRECATION")
                    startActivityAndCollapse(intent)
                }
            } catch (e: Exception) {
                LogUtil.e(AppConfig.TAG, "QSTileService: failed to launch MainActivity", e)
            }
        }

        if (isLocked) {
            unlockAndRun(launch)
        } else {
            launch()
        }
    }

    private fun registerStateReceiver() {
        if (mMsgReceive != null) return
        val receiver = ReceiveMessageHandler(this)
        mMsgReceive = receiver
        val filter = IntentFilter(AppConfig.BROADCAST_ACTION_ACTIVITY)
        ContextCompat.registerReceiver(applicationContext, receiver, filter, Utils.receiverFlags())
    }

    private fun unregisterStateReceiver() {
        val receiver = mMsgReceive ?: return
        mMsgReceive = null
        try {
            applicationContext.unregisterReceiver(receiver)
        } catch (e: Exception) {
            LogUtil.w(AppConfig.TAG, "QSTileService: unregisterReceiver skipped: ${e.message}")
        }
    }

    private class ReceiveMessageHandler(service: QSTileService) : BroadcastReceiver() {
        private val ref = SoftReference(service)
        override fun onReceive(ctx: Context?, intent: Intent?) {
            val key = intent?.getIntExtra("key", 0) ?: return
            ref.get()?.onServiceBroadcast(key)
        }
    }
}