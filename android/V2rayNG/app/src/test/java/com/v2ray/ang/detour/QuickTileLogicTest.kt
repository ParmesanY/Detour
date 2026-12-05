package com.v2ray.ang.detour

import com.v2ray.ang.detour.QuickTileLogic.TileClickDecision
import com.v2ray.ang.detour.QuickTileLogic.TilePhase
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Test

class QuickTileLogicTest {

    @Test
    fun `click starts directly when off with server and permission`() {
        val d = QuickTileLogic.decideClick(
            isCoreRunning = false,
            isPaused = false,
            pendingPhase = null,
            pendingSinceMs = 0L,
            lastClickMs = 0L,
            nowMs = 10_000L,
            hasServerOrStandalone = true,
            needsVpnPermission = false,
        )
        assertEquals(TileClickDecision.START_DIRECT, d)
    }

    @Test
    fun `click requests VPN permission when revoked or missing`() {
        val d = QuickTileLogic.decideClick(
            isCoreRunning = false,
            isPaused = false,
            pendingPhase = null,
            pendingSinceMs = 0L,
            lastClickMs = 0L,
            nowMs = 10_000L,
            hasServerOrStandalone = true,
            needsVpnPermission = true,
        )
        assertEquals(TileClickDecision.REQUEST_VPN_PERMISSION, d)
    }

    @Test
    fun `click opens app when no server configured and not standalone ByeDPI`() {
        val d = QuickTileLogic.decideClick(
            isCoreRunning = false,
            isPaused = false,
            pendingPhase = null,
            pendingSinceMs = 0L,
            lastClickMs = 0L,
            nowMs = 10_000L,
            hasServerOrStandalone = false,
            needsVpnPermission = false,
        )
        assertEquals(TileClickDecision.OPEN_APP_NO_SERVER, d)
    }

    @Test
    fun `click stops service when running or paused for bank`() {
        val stopRunning = QuickTileLogic.decideClick(
            isCoreRunning = true,
            isPaused = false,
            pendingPhase = null,
            pendingSinceMs = 0L,
            lastClickMs = 0L,
            nowMs = 10_000L,
            hasServerOrStandalone = true,
            needsVpnPermission = false,
        )
        val stopPaused = QuickTileLogic.decideClick(
            isCoreRunning = false,
            isPaused = true,
            pendingPhase = null,
            pendingSinceMs = 0L,
            lastClickMs = 0L,
            nowMs = 10_000L,
            hasServerOrStandalone = true,
            needsVpnPermission = false,
        )
        assertEquals(TileClickDecision.STOP_SERVICE, stopRunning)
        assertEquals(TileClickDecision.STOP_SERVICE, stopPaused)
    }

    @Test
    fun `rapid double tap and active transition are debounced and auto-expire after timeout`() {
        val doubleTap = QuickTileLogic.decideClick(
            isCoreRunning = false,
            isPaused = false,
            pendingPhase = null,
            pendingSinceMs = 0L,
            lastClickMs = 10_000L,
            nowMs = 10_250L,
            hasServerOrStandalone = true,
            needsVpnPermission = false,
        )
        assertEquals(TileClickDecision.IGNORE_BUSY, doubleTap)

        val duringConnecting = QuickTileLogic.decideClick(
            isCoreRunning = false,
            isPaused = false,
            pendingPhase = TilePhase.CONNECTING,
            pendingSinceMs = 10_000L,
            lastClickMs = 10_000L,
            nowMs = 12_000L,
            hasServerOrStandalone = true,
            needsVpnPermission = false,
        )
        assertEquals(TileClickDecision.IGNORE_BUSY, duringConnecting)

        // After 6s safety timeout, tile unlocks automatically so it can never get stuck
        val afterTimeout = QuickTileLogic.decideClick(
            isCoreRunning = false,
            isPaused = false,
            pendingPhase = TilePhase.CONNECTING,
            pendingSinceMs = 10_000L,
            lastClickMs = 10_000L,
            nowMs = 17_000L,
            hasServerOrStandalone = true,
            needsVpnPermission = false,
        )
        assertEquals(TileClickDecision.START_DIRECT, afterTimeout)
    }

    @Test
    fun `resolvePhase settles immediately when daemon state catches up`() {
        assertEquals(
            TilePhase.ON,
            QuickTileLogic.resolvePhase(
                isCoreRunning = true,
                isPaused = false,
                pendingPhase = TilePhase.CONNECTING,
                pendingSinceMs = 10_000L,
                nowMs = 10_400L,
            )
        )
        assertEquals(
            TilePhase.OFF,
            QuickTileLogic.resolvePhase(
                isCoreRunning = false,
                isPaused = false,
                pendingPhase = TilePhase.DISCONNECTING,
                pendingSinceMs = 10_000L,
                nowMs = 10_400L,
            )
        )
        assertEquals(
            TilePhase.PAUSED,
            QuickTileLogic.resolvePhase(
                isCoreRunning = false,
                isPaused = true,
                pendingPhase = null,
                pendingSinceMs = 0L,
                nowMs = 10_400L,
            )
        )
    }
}