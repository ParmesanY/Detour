package com.v2ray.ang.detour

import java.io.Serializable
import java.util.Locale

data class TrafficSnapshot(
    val downBps: Long,
    val upBps: Long,
    val sessionStartMs: Long,
) : Serializable {
    companion object {
        private const val serialVersionUID = 1L
    }
}

object TrafficTelemetry {
    private const val KB = 1024.0
    private const val MB = KB * 1024.0
    private const val GB = MB * 1024.0

    fun formatSpeedCompact(bytesPerSec: Long): String {
        val bps = bytesPerSec.coerceAtLeast(0L).toDouble()
        return when {
            bps < KB -> "${bps.toLong()} B/s"
            bps < MB -> String.format(Locale.US, "%.0f KB/s", bps / KB)
            bps < GB -> String.format(Locale.US, "%.1f MB/s", bps / MB)
            else -> String.format(Locale.US, "%.2f GB/s", bps / GB)
        }
    }

    fun formatDuration(elapsedMs: Long): String {
        val totalSec = (elapsedMs.coerceAtLeast(0L)) / 1000L
        val hours = totalSec / 3600L
        val minutes = (totalSec % 3600L) / 60L
        val seconds = totalSec % 60L
        return if (hours > 0L) {
            String.format(Locale.US, "%d:%02d:%02d", hours, minutes, seconds)
        } else {
            String.format(Locale.US, "%02d:%02d", minutes, seconds)
        }
    }
}