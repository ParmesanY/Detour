package com.v2ray.ang.detour

import android.app.AppOpsManager
import android.content.Context
import android.content.Intent
import android.os.Build
import android.os.Process
import android.provider.Settings
import com.v2ray.ang.handler.MmkvManager

/**
 * Apps that must not see the VPN: Russian banks, public services, marketplaces.
 *
 * They are always excluded from the tunnel, and while one of them is on screen the whole VPN is
 * paused (no tun interface at all), because they check for any active VPN, not only their own traffic.
 */
object SensitiveApps {
    const val PREF_PAUSE_ENABLED = "detour_pause_enabled"
    private const val PREF_PAUSE_APPS = "detour_pause_apps"
    private const val PREF_PRESET_APPLIED = "detour_pause_preset_v1"

    /** Selected on first start. Package names that are not installed are simply ignored. */
    val KNOWN_PACKAGES: Set<String> = AppPresets.SENSITIVE_DEFAULT_PACKAGES

    /** Words in an app name that suggest it belongs to the list (shown first in the picker). */
    val SUGGEST_NAME = Regex("(?i)банк|bank|госуслуг|налог|pay|пэй|кошел|wallet")

    fun isPauseEnabled(): Boolean = MmkvManager.decodeSettingsBool(PREF_PAUSE_ENABLED, true)

    fun setPauseEnabled(enabled: Boolean) {
        MmkvManager.encodeSettings(PREF_PAUSE_ENABLED, enabled)
    }

    fun selected(): Set<String> {
        if (!MmkvManager.decodeSettingsBool(PREF_PRESET_APPLIED, false)) {
            MmkvManager.encodeSettings(PREF_PAUSE_APPS, KNOWN_PACKAGES.toMutableSet())
            MmkvManager.encodeSettings(PREF_PRESET_APPLIED, true)
        }
        return MmkvManager.decodeSettingsStringSet(PREF_PAUSE_APPS)?.toSet() ?: emptySet()
    }

    fun setSelected(packages: Set<String>) {
        MmkvManager.encodeSettings(PREF_PRESET_APPLIED, true)
        MmkvManager.encodeSettings(PREF_PAUSE_APPS, packages.toMutableSet())
    }

    /** Merges all built-in banking and government package names into the current selection. */
    fun addKnownPackages(): Set<String> {
        val merged = selected() + KNOWN_PACKAGES
        setSelected(merged)
        return merged
    }

    /** Apps to keep out of the tunnel; empty when the feature is off. */
    fun excludedFromTunnel(): Set<String> = if (isPauseEnabled()) selected() else emptySet()

    /** "Usage access" lets us see which app is on screen without an accessibility service (banks flag those). */
    fun hasUsageAccess(context: Context): Boolean {
        val appOps = context.getSystemService(Context.APP_OPS_SERVICE) as? AppOpsManager ?: return false
        val mode = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            appOps.unsafeCheckOpNoThrow(AppOpsManager.OPSTR_GET_USAGE_STATS, Process.myUid(), context.packageName)
        } else {
            @Suppress("DEPRECATION")
            appOps.checkOpNoThrow(AppOpsManager.OPSTR_GET_USAGE_STATS, Process.myUid(), context.packageName)
        }
        return mode == AppOpsManager.MODE_ALLOWED
    }

    fun usageAccessSettingsIntent(): Intent = Intent(Settings.ACTION_USAGE_ACCESS_SETTINGS)
}