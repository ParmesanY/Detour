package com.v2ray.ang.detour

import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Test

class TrafficTelemetryTest {

    @Test
    fun `formatSpeedCompact formats bytes KB MB GB cleanly`() {
        assertEquals("0 B/s", TrafficTelemetry.formatSpeedCompact(-50))
        assertEquals("512 B/s", TrafficTelemetry.formatSpeedCompact(512))
        assertEquals("12 KB/s", TrafficTelemetry.formatSpeedCompact(12 * 1024))
        assertEquals("1.5 MB/s", TrafficTelemetry.formatSpeedCompact((1.5 * 1024 * 1024).toLong()))
        assertEquals("1.25 GB/s", TrafficTelemetry.formatSpeedCompact((1.25 * 1024 * 1024 * 1024).toLong()))
    }

    @Test
    fun `formatDuration formats mm-ss and h-mm-ss`() {
        assertEquals("00:00", TrafficTelemetry.formatDuration(0L))
        assertEquals("00:00", TrafficTelemetry.formatDuration(-1000L))
        assertEquals("05:09", TrafficTelemetry.formatDuration((5 * 60 + 9) * 1000L))
        assertEquals("1:02:03", TrafficTelemetry.formatDuration((3600 + 120 + 3) * 1000L))
    }
}