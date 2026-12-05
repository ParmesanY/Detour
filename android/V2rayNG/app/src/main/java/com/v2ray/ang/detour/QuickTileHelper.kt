package com.v2ray.ang.detour

import android.app.StatusBarManager
import android.content.ComponentName
import android.content.Context
import android.graphics.drawable.Icon
import android.os.Build
import android.service.quicksettings.TileService
import com.v2ray.ang.AppConfig
import com.v2ray.ang.R
import com.v2ray.ang.service.QSTileService
import com.v2ray.ang.util.LogUtil

/**
 * Keeps the Quick Settings tile synchronized across process & lifecycle boundaries and offers
 * a one-tap system prompt to pin the tile to the shade on Android 13+ (API 33+).
 */
object QuickTileHelper {

    enum class AddTileOutcome {
        ADDED,
        ALREADY_ADDED,
        DECLINED,
        UNSUPPORTED_OS,
        ERROR,
    }

    /**
     * Notifies SystemUI to re-bind [QSTileService] and refresh its state immediately,
     * even when the notification shade is closed.
     */
    fun requestTileSync(context: Context?) {
        val appCtx = context?.applicationContext ?: return
        try {
            TileService.requestListeningState(
                appCtx,
                ComponentName(appCtx, QSTileService::class.java),
            )
        } catch (e: Exception) {
            LogUtil.w(AppConfig.TAG, "QuickTileHelper: requestListeningState skipped: ${e.message}")
        }
    }

    /**
     * Opens Android 13+'s native "Add Quick Settings tile" bottom sheet.
     * On older Android versions invokes [onResult] with [AddTileOutcome.UNSUPPORTED_OS].
     */
    fun requestAddTile(context: Context, onResult: (AddTileOutcome) -> Unit) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU) {
            onResult(AddTileOutcome.UNSUPPORTED_OS)
            return
        }
        try {
            val sbm = context.getSystemService(StatusBarManager::class.java)
            if (sbm == null) {
                onResult(AddTileOutcome.ERROR)
                return
            }
            sbm.requestAddTileService(
                ComponentName(context, QSTileService::class.java),
                context.getString(R.string.app_name),
                Icon.createWithResource(context, R.drawable.ic_stat_name),
                context.mainExecutor,
            ) { code ->
                val outcome = when (code) {
                    StatusBarManager.TILE_ADD_REQUEST_RESULT_TILE_ADDED -> AddTileOutcome.ADDED
                    StatusBarManager.TILE_ADD_REQUEST_RESULT_TILE_ALREADY_ADDED -> AddTileOutcome.ALREADY_ADDED
                    StatusBarManager.TILE_ADD_REQUEST_RESULT_TILE_NOT_ADDED -> AddTileOutcome.DECLINED
                    else -> AddTileOutcome.ERROR
                }
                onResult(outcome)
            }
        } catch (e: Exception) {
            LogUtil.e(AppConfig.TAG, "QuickTileHelper: requestAddTile failed", e)
            onResult(AddTileOutcome.ERROR)
        }
    }
}