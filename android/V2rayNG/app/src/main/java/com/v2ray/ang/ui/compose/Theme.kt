package com.v2ray.ang.ui.compose

import android.app.Activity
import android.os.Build
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.dynamicDarkColorScheme
import androidx.compose.material3.dynamicLightColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.Immutable
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.runtime.getValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.core.view.WindowCompat
import com.v2ray.ang.AppConfig
import com.v2ray.ang.handler.MmkvManager
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/**
 * Exact Detour "Graphite" design tokens mirrored from Desktop Themes/Graphite.Dark.xaml & Light.xaml.
 */
@Immutable
data class DetourColors(
    val background: Color,
    val surface: Color,
    val panel: Color,
    val panelHeader: Color,
    val line: Color,
    val accent: Color,
    val accentSoft: Color,
    val onAccent: Color,
    val warn: Color,
    val error: Color,
    val success: Color,
    val idle: Color,
    val label: Color,
    val textPrimary: Color,
    val textSecondary: Color,
)

private val GraphiteDarkTokens = DetourColors(
    background = Color(0xFF0B0D10),
    surface = Color(0xFF101317),
    panel = Color(0xFF14171C),
    panelHeader = Color(0xFF181C22),
    line = Color(0xFF262B33),
    accent = Color(0xFF4F8CFF),
    accentSoft = Color(0x264F8CFF),
    onAccent = Color(0xFFFFFFFF),
    warn = Color(0xFFE0A040),
    error = Color(0xFFF0524F),
    success = Color(0xFF34D399),
    idle = Color(0xFF5C6470),
    label = Color(0xFF6E7783),
    textPrimary = Color(0xFFE4E7EB),
    textSecondary = Color(0xFF9AA3AE),
)

private val GraphiteLightTokens = DetourColors(
    background = Color(0xFFECEEF1),
    surface = Color(0xFFF7F8FA),
    panel = Color(0xFFFFFFFF),
    panelHeader = Color(0xFFF6F7F9),
    line = Color(0xFFDDE1E6),
    accent = Color(0xFF2F6FE8),
    accentSoft = Color(0x1A2F6FE8),
    onAccent = Color(0xFFFFFFFF),
    warn = Color(0xFFB7791F),
    error = Color(0xFFD93B38),
    success = Color(0xFF16A34A),
    idle = Color(0xFF9AA2AD),
    label = Color(0xFF7A838F),
    textPrimary = Color(0xFF14171C),
    textSecondary = Color(0xFF4B5563),
)

private val LightColor = lightColorScheme(
    primary = Color(0xFF2F6FE8),
    onPrimary = Color(0xFFFFFFFF),
    primaryContainer = Color(0xFFDCE7FC),
    onPrimaryContainer = Color(0xFF1C3F8A),
    secondary = Color(0xFF2F6FE8),
    onSecondary = Color(0xFFFFFFFF),
    secondaryContainer = Color(0xFFE3ECFD),
    onSecondaryContainer = Color(0xFF1C3F8A),
    tertiary = Color(0xFF16A34A),
    onTertiary = Color(0xFFFFFFFF),
    tertiaryContainer = Color(0xFFD9F7E5),
    onTertiaryContainer = Color(0xFF0A4722),
    error = Color(0xFFD93B38),
    errorContainer = Color(0xFFFFDAD6),
    onError = Color(0xFFFFFFFF),
    onErrorContainer = Color(0xFF410002),
    background = Color(0xFFECEEF1),
    onBackground = Color(0xFF14171C),
    surface = Color(0xFFFFFFFF),
    onSurface = Color(0xFF14171C),
    surfaceVariant = Color(0xFFF6F7F9),
    onSurfaceVariant = Color(0xFF4B5563),
    outline = Color(0xFFDDE1E6),
    outlineVariant = Color(0xFFE3E6EA),
    inverseSurface = Color(0xFF181C22),
    inverseOnSurface = Color(0xFFE4E7EB),
    inversePrimary = Color(0xFF4F8CFF),
    scrim = Color(0xFF000000),
    surfaceTint = Color(0xFF2F6FE8),
    surfaceContainerLowest = Color(0xFFFFFFFF),
    surfaceContainerLow = Color(0xFFF7F8FA),
    surfaceContainer = Color(0xFFF6F7F9),
    surfaceContainerHigh = Color(0xFFECEEF1),
    surfaceContainerHighest = Color(0xFFE2E5E9),
)

private val DarkColor = darkColorScheme(
    primary = Color(0xFF4F8CFF),
    onPrimary = Color(0xFFFFFFFF),
    primaryContainer = Color(0xFF1E3254),
    onPrimaryContainer = Color(0xFFD6E4FF),
    secondary = Color(0xFF4F8CFF),
    onSecondary = Color(0xFFFFFFFF),
    secondaryContainer = Color(0xFF1B2B47),
    onSecondaryContainer = Color(0xFFD6E4FF),
    tertiary = Color(0xFF34D399),
    onTertiary = Color(0xFF042F1E),
    tertiaryContainer = Color(0xFF0F3D2C),
    onTertiaryContainer = Color(0xFFA7F3D0),
    error = Color(0xFFF0524F),
    errorContainer = Color(0xFF4B1615),
    onError = Color(0xFFFFFFFF),
    onErrorContainer = Color(0xFFFFDAD6),
    background = Color(0xFF0B0D10),
    onBackground = Color(0xFFE4E7EB),
    surface = Color(0xFF14171C),
    onSurface = Color(0xFFE4E7EB),
    surfaceVariant = Color(0xFF181C22),
    onSurfaceVariant = Color(0xFF9AA3AE),
    outline = Color(0xFF262B33),
    outlineVariant = Color(0xFF20242B),
    inverseSurface = Color(0xFFE4E7EB),
    inverseOnSurface = Color(0xFF14171C),
    inversePrimary = Color(0xFF2F6FE8),
    scrim = Color(0xFF000000),
    surfaceTint = Color(0xFF4F8CFF),
    surfaceContainerLowest = Color(0xFF0B0D10),
    surfaceContainerLow = Color(0xFF101317),
    surfaceContainer = Color(0xFF14171C),
    surfaceContainerHigh = Color(0xFF181C22),
    surfaceContainerHighest = Color(0xFF20252C),
)

// Semantic Colors (Detour Graphite)
val colorPing = Color(0xFF34D399)
val colorPingRed = Color(0xFFF0524F)
val colorConfigType = Color(0xFF4F8CFF)
val colorFabActive = Color(0xFF4F8CFF)
val colorFabInactiveLight = Color(0xFF9AA2AD)
val colorFabInactiveDark = Color(0xFF5C6470)
val dividerColorLight = Color(0xFFDDE1E6)
val dividerColorDark = Color(0xFF262B33)

// Toast Colors
val toastNormalBgLight = Color(0xE6181C22)
val toastNormalBgDark = Color(0xE620252C)
val toastSuccessBg = Color(0xE615803D)
val toastErrorBg = Color(0xE6B91C1C)
val toastInfoBg = Color(0xE62F6FE8)
val toastIconCircleBg = Color(0x33FFFFFF)
val toastTextColor = Color.White

object ThemeManager {
    private val _themeMode = MutableStateFlow(
        MmkvManager.decodeSettingsString(AppConfig.PREF_UI_MODE_NIGHT, "0") ?: "0"
    )
    val themeMode: StateFlow<String> = _themeMode.asStateFlow()

    // Detour uses its signature Graphite theme by default; Material You Dynamic Color stays optional.
    private val _dynamicColorEnabled = MutableStateFlow(
        MmkvManager.decodeSettingsBool(AppConfig.PREF_DYNAMIC_COLOR, false)
    )
    val dynamicColorEnabled: StateFlow<Boolean> = _dynamicColorEnabled.asStateFlow()

    fun setThemeMode(mode: String) {
        MmkvManager.encodeSettings(AppConfig.PREF_UI_MODE_NIGHT, mode)
        _themeMode.value = mode
    }

    fun setDynamicColorEnabled(enabled: Boolean) {
        MmkvManager.encodeSettings(AppConfig.PREF_DYNAMIC_COLOR, enabled)
        _dynamicColorEnabled.value = enabled
    }

    fun refresh() {
        _themeMode.value =
            MmkvManager.decodeSettingsString(AppConfig.PREF_UI_MODE_NIGHT, "0") ?: "0"
        _dynamicColorEnabled.value =
            MmkvManager.decodeSettingsBool(AppConfig.PREF_DYNAMIC_COLOR, false)
    }
}

@Composable
fun resolveDarkTheme(): Boolean {
    val mode by ThemeManager.themeMode.collectAsState()
    return when (mode) {
        "1" -> false
        "2" -> true
        else -> isSystemInDarkTheme()
    }
}

val LocalDarkTheme = compositionLocalOf { true }
val LocalDetourColors = compositionLocalOf { GraphiteDarkTokens }

@Composable
fun AppTheme(
    darkTheme: Boolean = resolveDarkTheme(),
    content: @Composable () -> Unit
) {
    val dynamicColor by ThemeManager.dynamicColorEnabled.collectAsState()
    val context = LocalContext.current
    val detourColors = if (darkTheme) GraphiteDarkTokens else GraphiteLightTokens
    val colorScheme = when {
        dynamicColor && Build.VERSION.SDK_INT >= Build.VERSION_CODES.S -> {
            if (darkTheme) dynamicDarkColorScheme(context) else dynamicLightColorScheme(context)
        }

        darkTheme -> DarkColor
        else -> LightColor
    }
    val snackbarController = rememberAppSnackbarController()

    val view = LocalView.current
    if (!view.isInEditMode) {
        SideEffect {
            val activity = view.context as? Activity ?: return@SideEffect
            val window = activity.window
            WindowCompat.getInsetsController(window, view).apply {
                isAppearanceLightStatusBars = !darkTheme
                isAppearanceLightNavigationBars = !darkTheme
            }
        }
    }

    CompositionLocalProvider(
        LocalDarkTheme provides darkTheme,
        LocalDetourColors provides detourColors,
        LocalAppSnackbar provides snackbarController
    ) {
        MaterialTheme(colorScheme = colorScheme) {
            Box(modifier = Modifier.fillMaxSize()) {
                AppSnackbarBridge(controller = snackbarController)
                content()
                AppSnackbarHost(hostState = snackbarController.hostState)
            }
        }
    }
}