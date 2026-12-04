package com.v2ray.ang.detour

import android.app.usage.UsageEvents
import android.app.usage.UsageStatsManager
import android.content.Context
import android.os.Handler
import android.os.HandlerThread
import android.os.PowerManager
import com.v2ray.ang.AppConfig
import com.v2ray.ang.util.LogUtil

/**
 * Polls usage events to learn which app is on screen and reports when a sensitive app comes up
 * (immediately) or goes away (after it has been gone for [RESUME_DELAY_MS]).
 *
 * [onChange] runs on the watcher's own thread: a package name means "pause", null means "resume".
 */
class ForegroundAppWatcher(
    private val context: Context,
    private val onChange: (String?) -> Unit
) {
    companion object {
        private const val POLL_MS = 400L
        private const val POLL_SCREEN_OFF_MS = 5000L
        const val RESUME_DELAY_MS = 1500L
        private const val FIRST_LOOKBACK_MS = 10 * 60 * 1000L
        private const val OVERLAP_MS = 2000L
        private const val REFRESH_SELECTED_MS = 10_000L

        /** Short-lived system screens that open on top of an app; they don't change who is "on screen". */
        private val NEUTRAL = setOf(
            "android",
            "com.android.systemui",
            "com.android.permissioncontroller",
            "com.google.android.permissioncontroller",
            "com.android.packageinstaller",
            "com.google.android.packageinstaller",
            "com.android.intentresolver",
        )
    }

    private val usageStats = context.getSystemService(Context.USAGE_STATS_SERVICE) as? UsageStatsManager
    private val power = context.getSystemService(Context.POWER_SERVICE) as? PowerManager
    private var thread: HandlerThread? = null
    private var handler: Handler? = null

    private var lastQuery = 0L
    private var lastSelectedRefresh = 0L
    private var cachedSelected: Set<String> = emptySet()
    private var foreground: String? = null
    private var reported: String? = null
    private var clearSince = 0L

    private val tick = object : Runnable {
        override fun run() {
            val interactive = power?.isInteractive != false
            if (interactive) {
                try {
                    poll()
                } catch (e: Exception) {
                    LogUtil.e(AppConfig.TAG, "Detour pause: usage poll failed", e)
                }
            }
            handler?.postDelayed(this, if (interactive) POLL_MS else POLL_SCREEN_OFF_MS)
        }
    }

    @Synchronized
    fun start() {
        if (thread != null || usageStats == null) return
        val t = HandlerThread("detour-app-watcher").also { it.start() }
        thread = t
        handler = Handler(t.looper).also { it.post(tick) }
    }

    @Synchronized
    fun stop() {
        handler?.removeCallbacksAndMessages(null)
        handler = null
        thread?.quitSafely()
        thread = null
    }

    private fun poll() {
        val stats = usageStats ?: return
        val now = System.currentTimeMillis()
        val from = if (lastQuery == 0L) now - FIRST_LOOKBACK_MS else lastQuery - OVERLAP_MS
        lastQuery = now

        val events = stats.queryEvents(from, now)
        val event = UsageEvents.Event()
        var latestTime = Long.MIN_VALUE
        var latest: String? = null
        while (events.hasNextEvent()) {
            events.getNextEvent(event)
            // MOVE_TO_FOREGROUND == ACTIVITY_RESUMED (1) on every API level.
            @Suppress("DEPRECATION")
            if (event.eventType == UsageEvents.Event.MOVE_TO_FOREGROUND && event.timeStamp >= latestTime) {
                latestTime = event.timeStamp
                latest = event.packageName
            }
        }
        if (latest != null && latest !in NEUTRAL) {
            foreground = latest
        }

        if (now - lastSelectedRefresh >= REFRESH_SELECTED_MS) {
            cachedSelected = SensitiveApps.selected()
            lastSelectedRefresh = now
        }
        val sensitive = foreground?.takeIf { it != context.packageName && it in cachedSelected }
        if (sensitive != null) {
            clearSince = 0L
            if (sensitive != reported) {
                reported = sensitive
                onChange(sensitive)
            }
        } else if (reported != null) {
            if (clearSince == 0L) clearSince = now
            if (now - clearSince >= RESUME_DELAY_MS) {
                reported = null
                clearSince = 0L
                onChange(null)
            }
        }
    }
}
