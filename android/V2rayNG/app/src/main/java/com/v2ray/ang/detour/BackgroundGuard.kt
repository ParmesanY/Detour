package com.v2ray.ang.detour

import android.annotation.SuppressLint
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.PowerManager
import android.provider.Settings
import com.v2ray.ang.handler.MmkvManager

/**
 * Checks Android Doze / battery optimization status and provides safe OEM-specific shortcuts
 * so aggressive firmware (Xiaomi HyperOS/MIUI, Samsung One UI, Huawei/Honor, ColorOS/Vivo)
 * does not terminate Detour's background VPN service.
 */
object BackgroundGuard {

    enum class OemFamily {
        XIAOMI,
        SAMSUNG,
        HUAWEI_HONOR,
        BBK_COLOROS,
        STANDARD,
    }

    fun detectOem(
        manufacturer: String? = Build.MANUFACTURER,
        brand: String? = Build.BRAND,
    ): OemFamily {
        val combined = "${manufacturer.orEmpty()} ${brand.orEmpty()}".lowercase()
        return when {
            combined.contains("xiaomi") || combined.contains("redmi") ||
                combined.contains("poco") || combined.contains("blackshark") -> OemFamily.XIAOMI
            combined.contains("samsung") -> OemFamily.SAMSUNG
            combined.contains("huawei") || combined.contains("honor") -> OemFamily.HUAWEI_HONOR
            combined.contains("oppo") || combined.contains("realme") ||
                combined.contains("oneplus") || combined.contains("vivo") ||
                combined.contains("iqoo") -> OemFamily.BBK_COLOROS
            else -> OemFamily.STANDARD
        }
    }

    fun isIgnoringBatteryOptimizations(context: Context): Boolean {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.M) return true
        val pm = context.getSystemService(Context.POWER_SERVICE) as? PowerManager ?: return true
        return pm.isIgnoringBatteryOptimizations(context.packageName)
    }

    @SuppressLint("BatteryLife")
    fun requestIgnoreBatteryIntent(context: Context): Intent {
        return Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS).apply {
            data = Uri.parse("package:${context.packageName}")
        }
    }

    private const val PREF_VPN_ALWAYS_ON = "detour_vpn_always_on"
    private const val PREF_VPN_LOCKDOWN = "detour_vpn_lockdown"

    fun recordAlwaysOnState(alwaysOn: Boolean, lockdown: Boolean) {
        MmkvManager.encodeSettings(PREF_VPN_ALWAYS_ON, alwaysOn)
        MmkvManager.encodeSettings(PREF_VPN_LOCKDOWN, lockdown)
    }

    fun isAlwaysOnRecorded(): Boolean =
        MmkvManager.decodeSettingsBool(PREF_VPN_ALWAYS_ON, false)

    fun isLockdownRecorded(): Boolean =
        MmkvManager.decodeSettingsBool(PREF_VPN_LOCKDOWN, false)

    fun vpnSettingsIntent(): Intent {
        return Intent(Settings.ACTION_VPN_SETTINGS)
    }

    fun fallbackBatterySettingsIntent(): Intent {
        return Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)
    }

    /**
     * Returns a verified resolvable Intent to the OEM's autostart / background activity screen,
     * or null when the device does not ship that component.
     */
    fun oemAutostartIntent(context: Context, oem: OemFamily = detectOem()): Intent? {
        val candidates: List<Pair<String, String>> = when (oem) {
            OemFamily.XIAOMI -> listOf(
                "com.miui.securitycenter" to "com.miui.permcenter.autostart.AutoStartManagementActivity",
                "com.miui.securitycenter" to "com.miui.powercenter.PowerSettings",
            )
            OemFamily.HUAWEI_HONOR -> listOf(
                "com.huawei.systemmanager" to "com.huawei.systemmanager.startupmgr.ui.StartupNormalAppListActivity",
                "com.huawei.systemmanager" to "com.huawei.systemmanager.optimize.process.ProtectActivity",
            )
            OemFamily.BBK_COLOROS -> listOf(
                "com.coloros.safecenter" to "com.coloros.safecenter.permission.startup.StartupAppListActivity",
                "com.oplus.battery" to "com.oplus.powermanager.fuelgaue.PowerUsageModelActivity",
                "com.iqoo.secure" to "com.iqoo.secure.ui.phoneoptimize.AddWhiteListActivity",
                "com.vivo.permissionmanager" to "com.vivo.permissionmanager.activity.BgStartUpManagerActivity",
            )
            OemFamily.SAMSUNG -> listOf(
                "com.samsung.android.lool" to "com.samsung.android.sm.battery.ui.BatteryActivity",
                "com.samsung.android.sm_cn" to "com.samsung.android.sm.ui.ram.AutoRunActivity",
            )
            OemFamily.STANDARD -> emptyList()
        }

        val pm = context.packageManager
        for ((pkg, cls) in candidates) {
            val intent = Intent().setComponent(ComponentName(pkg, cls))
            if (pm.resolveActivity(intent, 0) != null) {
                return intent
            }
        }
        return null
    }
}