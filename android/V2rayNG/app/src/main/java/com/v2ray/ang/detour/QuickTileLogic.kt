package com.v2ray.ang.detour

/**
 * Pure state machine and click decision logic for Detour's Quick Settings tile.
 *
 * Prevents classic Android VPN tile bugs:
 * - Never trusts stale cached `qsTile.state`; always decides from real daemon state.
 * - Debounces accidental double taps.
 * - Guards CONNECTING / DISCONNECTING transitions with an automatic timeout so the tile
 *   can never get permanently stuck.
 * - Handles bank-pause state, missing VPN permission, and missing server gracefully.
 */
object QuickTileLogic {

    const val CLICK_DEBOUNCE_MS = 500L
    const val TRANSITION_TIMEOUT_MS = 6000L

    enum class TilePhase {
        OFF,
        CONNECTING,
        ON,
        PAUSED,
        DISCONNECTING,
    }

    enum class TileClickDecision {
        START_DIRECT,
        STOP_SERVICE,
        REQUEST_VPN_PERMISSION,
        OPEN_APP_NO_SERVER,
        IGNORE_BUSY,
    }

    /**
     * Resolves the authoritative tile phase from real daemon state plus any recent transition.
     */
    fun resolvePhase(
        isCoreRunning: Boolean,
        isPaused: Boolean,
        pendingPhase: TilePhase?,
        pendingSinceMs: Long,
        nowMs: Long,
    ): TilePhase {
        val withinWindow = pendingPhase != null &&
            nowMs >= pendingSinceMs &&
            (nowMs - pendingSinceMs) < TRANSITION_TIMEOUT_MS

        if (withinWindow) {
            when (pendingPhase) {
                TilePhase.CONNECTING -> {
                    if (isCoreRunning) return TilePhase.ON
                    if (isPaused) return TilePhase.PAUSED
                    return TilePhase.CONNECTING
                }
                TilePhase.DISCONNECTING -> {
                    if (!isCoreRunning && !isPaused) return TilePhase.OFF
                    return TilePhase.DISCONNECTING
                }
                else -> {}
            }
        }

        return when {
            isCoreRunning -> TilePhase.ON
            isPaused -> TilePhase.PAUSED
            else -> TilePhase.OFF
        }
    }

    /**
     * Decides what clicking the Quick Settings tile should do based on authoritative state.
     */
    fun decideClick(
        isCoreRunning: Boolean,
        isPaused: Boolean,
        pendingPhase: TilePhase?,
        pendingSinceMs: Long,
        lastClickMs: Long,
        nowMs: Long,
        hasServerOrStandalone: Boolean,
        needsVpnPermission: Boolean,
    ): TileClickDecision {
        if (lastClickMs > 0L && nowMs >= lastClickMs && (nowMs - lastClickMs) < CLICK_DEBOUNCE_MS) {
            return TileClickDecision.IGNORE_BUSY
        }

        val phase = resolvePhase(isCoreRunning, isPaused, pendingPhase, pendingSinceMs, nowMs)
        if (phase == TilePhase.CONNECTING || phase == TilePhase.DISCONNECTING) {
            return TileClickDecision.IGNORE_BUSY
        }

        if (phase == TilePhase.ON || phase == TilePhase.PAUSED) {
            return TileClickDecision.STOP_SERVICE
        }

        if (!hasServerOrStandalone) {
            return TileClickDecision.OPEN_APP_NO_SERVER
        }

        if (needsVpnPermission) {
            return TileClickDecision.REQUEST_VPN_PERMISSION
        }

        return TileClickDecision.START_DIRECT
    }
}