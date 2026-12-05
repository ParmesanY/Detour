package com.v2ray.ang.ui.detour

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.v2ray.ang.R
import com.v2ray.ang.detour.ByeDpiConfig
import com.v2ray.ang.detour.ByeDpiMode
import com.v2ray.ang.detour.QuickRules
import com.v2ray.ang.detour.ProviderLinks
import com.v2ray.ang.detour.SensitiveApps
import com.v2ray.ang.detour.TrafficTelemetry
import kotlinx.coroutines.delay
import com.v2ray.ang.handler.MmkvManager
import com.v2ray.ang.ui.compose.LocalDetourColors
import com.v2ray.ang.ui.main.MainAction
import com.v2ray.ang.ui.main.MainDestination

/**
 * Desktop Detour "ConnectionPanelView" style hero card + Graphite quick-action bar.
 *
 * Uses flat 1dp-bordered panels, square LED status indicator, monospace readouts,
 * segmented mode switcher (VPN | ByeDPI), and a flat square-ish cobalt connect button.
 */
@Composable
fun DetourConnectionPanel(
    isRunning: Boolean,
    selectedGuid: String?,
    statusText: String,
    downBps: Long,
    upBps: Long,
    sessionStartMs: Long,
    hasServers: Boolean,
    onAction: (MainAction) -> Unit,
    onNavigate: (MainDestination) -> Unit,
) {
    val colors = LocalDetourColors.current
    var refreshTick by remember { mutableIntStateOf(0) }
    val lifecycleOwner = LocalLifecycleOwner.current
    DisposableEffect(lifecycleOwner) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) {
                refreshTick++
            }
        }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
    }

    val pauseOn = remember(refreshTick) { SensitiveApps.isPauseEnabled() }
    val byeDpiMode = remember(refreshTick) { ByeDpiConfig.mode() }
    val quickRulesCount = remember(refreshTick) { QuickRules.activeRuleCount() }
    val profile = remember(selectedGuid, refreshTick) {
        selectedGuid?.let { MmkvManager.decodeServerConfig(it) }
    }
    val delayMillis = remember(selectedGuid, refreshTick, statusText) {
        selectedGuid?.let { MmkvManager.decodeServerAffiliationInfo(it)?.testDelayMillis } ?: 0L
    }

    val isStandaloneByeDpi = byeDpiMode == ByeDpiMode.STANDALONE
    val activeTitle = when {
        isStandaloneByeDpi -> stringResource(R.string.detour_tile_byedpi_only)
        profile != null -> profile.remarks.ifBlank { profile.server.orEmpty() }
        else -> stringResource(R.string.detour_panel_no_server)
    }
    val protocolBadge = when {
        isStandaloneByeDpi -> "BYEDPI"
        profile != null -> buildList {
            add(profile.configType.name)
            profile.network?.takeIf { it.isNotBlank() && !it.equals("tcp", true) }?.let { add(it.uppercase()) }
            profile.security?.takeIf { it.isNotBlank() && !it.equals("none", true) }?.let { add(it.uppercase()) }
        }.joinToString(" · ")
        else -> null
    }

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .background(colors.background)
            .padding(horizontal = 12.dp, vertical = 8.dp),
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        // 1. Flat Graphite Connection Panel (mirrors Desktop ConnectionPanelView.xaml)
        val panelShape = RoundedCornerShape(6.dp)
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .clip(panelShape)
                .background(colors.panel)
                .border(1.dp, colors.line, panelShape),
        ) {
            // Header strip: LED square + STATUS + ONLINE/OFFLINE + segmented VPN | ByeDPI
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .background(colors.panelHeader)
                    .padding(horizontal = 12.dp, vertical = 8.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.SpaceBetween,
            ) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Box(
                        modifier = Modifier
                            .size(8.dp)
                            .background(if (isRunning) colors.accent else colors.idle)
                    )
                    Spacer(Modifier.width(8.dp))
                    Text(
                        text = stringResource(R.string.detour_panel_status_label),
                        fontFamily = FontFamily.Monospace,
                        fontSize = 10.sp,
                        color = colors.label,
                    )
                    Spacer(Modifier.width(8.dp))
                    Text(
                        text = stringResource(
                            if (isRunning) R.string.detour_panel_online else R.string.detour_panel_offline
                        ),
                        fontFamily = FontFamily.Monospace,
                        fontSize = 11.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = if (isRunning) colors.accent else colors.textSecondary,
                    )
                }

                // Segmented mode toggle: VPN | ByeDPI
                Row(
                    modifier = Modifier
                        .clip(RoundedCornerShape(4.dp))
                        .background(colors.background)
                        .border(1.dp, colors.line, RoundedCornerShape(4.dp))
                        .padding(2.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    SegmentTab(
                        text = "VPN",
                        selected = !isStandaloneByeDpi,
                        onClick = {
                            if (isStandaloneByeDpi) {
                                ByeDpiConfig.setMode(ByeDpiMode.OFF)
                                refreshTick++
                                if (isRunning) onAction(MainAction.RestartService)
                            }
                        },
                    )
                    SegmentTab(
                        text = "ByeDPI",
                        selected = isStandaloneByeDpi,
                        onClick = {
                            if (!isStandaloneByeDpi) {
                                ByeDpiConfig.setMode(ByeDpiMode.STANDALONE)
                                refreshTick++
                                if (isRunning) onAction(MainAction.RestartService)
                            }
                        },
                    )
                }
            }
            HorizontalDivider(thickness = 1.dp, color = colors.line)

            // Body: active node + protocol badge + latency readout + flat DetourConnectButton
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(12.dp),
                verticalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clickable(enabled = isRunning) { onAction(MainAction.TestCurrentServer) },
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween,
                ) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            text = activeTitle,
                            style = MaterialTheme.typography.titleMedium,
                            fontWeight = FontWeight.SemiBold,
                            color = colors.textPrimary,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                        )
                        Spacer(Modifier.height(2.dp))
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                        ) {
                            if (protocolBadge != null) {
                                Text(
                                    text = protocolBadge,
                                    fontFamily = FontFamily.Monospace,
                                    fontSize = 10.5.sp,
                                    fontWeight = FontWeight.Medium,
                                    color = colors.accent,
                                    modifier = Modifier
                                        .clip(RoundedCornerShape(3.dp))
                                        .background(colors.accentSoft)
                                        .padding(horizontal = 6.dp, vertical = 2.dp),
                                )
                            }
                            Text(
                                text = statusText,
                                fontFamily = FontFamily.Monospace,
                                fontSize = 11.sp,
                                color = colors.textSecondary,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                            )
                        }
                    }

                    if (!isStandaloneByeDpi && delayMillis > 0L) {
                        Spacer(Modifier.width(8.dp))
                        SignalPingBadge(delayMs = delayMillis)
                    }
                }

                // Live Up/Down throughput + session duration bar when connected
                if (isRunning) {
                    var nowMs by remember(sessionStartMs) { mutableLongStateOf(System.currentTimeMillis()) }
                    LaunchedEffect(isRunning, sessionStartMs) {
                        while (isRunning) {
                            nowMs = System.currentTimeMillis()
                            delay(1000L)
                        }
                    }
                    val elapsedMs = if (sessionStartMs > 0L) (nowMs - sessionStartMs).coerceAtLeast(0L) else 0L
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(4.dp))
                            .background(colors.panelHeader)
                            .border(1.dp, colors.line, RoundedCornerShape(4.dp))
                            .padding(horizontal = 10.dp, vertical = 6.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.SpaceBetween,
                    ) {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(10.dp),
                        ) {
                            Text(
                                text = "↓ ${TrafficTelemetry.formatSpeedCompact(downBps)}",
                                fontFamily = FontFamily.Monospace,
                                fontSize = 11.5.sp,
                                fontWeight = FontWeight.Medium,
                                color = colors.success,
                            )
                            Text(
                                text = "↑ ${TrafficTelemetry.formatSpeedCompact(upBps)}",
                                fontFamily = FontFamily.Monospace,
                                fontSize = 11.5.sp,
                                color = colors.textSecondary,
                            )
                        }
                        Text(
                            text = TrafficTelemetry.formatDuration(elapsedMs),
                            fontFamily = FontFamily.Monospace,
                            fontSize = 11.5.sp,
                            color = colors.label,
                        )
                    }
                }

                // Big flat square-ish Connect Button (mirrors Desktop DetourConnectButton)
                val btnShape = RoundedCornerShape(5.dp)
                if (isRunning) {
                    OutlinedButton(
                        onClick = { onAction(MainAction.ToggleService) },
                        shape = btnShape,
                        border = BorderStroke(1.dp, colors.accent),
                        colors = ButtonDefaults.outlinedButtonColors(
                            containerColor = colors.accentSoft,
                            contentColor = colors.accent,
                        ),
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(44.dp),
                    ) {
                        Text(
                            text = stringResource(R.string.detour_panel_disconnect),
                            fontFamily = FontFamily.Monospace,
                            fontSize = 13.sp,
                            fontWeight = FontWeight.SemiBold,
                        )
                    }
                } else {
                    Button(
                        onClick = { onAction(MainAction.ToggleService) },
                        shape = btnShape,
                        colors = ButtonDefaults.buttonColors(
                            containerColor = colors.accent,
                            contentColor = colors.onAccent,
                        ),
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(44.dp),
                    ) {
                        Text(
                            text = stringResource(R.string.detour_panel_connect),
                            fontFamily = FontFamily.Monospace,
                            fontSize = 13.sp,
                            fontWeight = FontWeight.SemiBold,
                        )
                    }
                }
            }
        }

        // 2. Graphite Quick-Action Strip
        val scroll = rememberScrollState()
        val dpiLabel = when (byeDpiMode) {
            ByeDpiMode.OFF -> stringResource(R.string.detour_chip_dpi_off)
            ByeDpiMode.SELECTIVE -> stringResource(R.string.detour_chip_dpi_selective)
            ByeDpiMode.STANDALONE -> stringResource(R.string.detour_chip_dpi_standalone)
        }
        val pauseLabel = stringResource(
            if (pauseOn) R.string.detour_chip_pause_on else R.string.detour_chip_pause_off
        )
        val rulesLabel = if (quickRulesCount > 0) {
            stringResource(R.string.detour_chip_rules_count, quickRulesCount)
        } else {
            stringResource(R.string.detour_chip_rules)
        }

        Row(
            modifier = Modifier
                .fillMaxWidth()
                .horizontalScroll(scroll),
            horizontalArrangement = Arrangement.spacedBy(6.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            GraphiteQuickButton(
                label = dpiLabel,
                iconRes = R.drawable.ic_flash_on_24dp,
                active = byeDpiMode != ByeDpiMode.OFF,
                onClick = { onNavigate(MainDestination.DpiBypass) },
            )
            GraphiteQuickButton(
                label = pauseLabel,
                iconRes = R.drawable.ic_privacy_24dp,
                active = pauseOn,
                onClick = { onNavigate(MainDestination.VpnPause) },
            )
            GraphiteQuickButton(
                label = rulesLabel,
                iconRes = R.drawable.ic_routing_24dp,
                active = quickRulesCount > 0,
                onClick = { onNavigate(MainDestination.QuickRules) },
            )
            GraphiteQuickButton(
                label = stringResource(R.string.detour_chip_check),
                iconRes = R.drawable.ic_lock_24dp,
                active = false,
                onClick = { onNavigate(MainDestination.VpnCheck) },
            )
            if (hasServers) {
                GraphiteQuickButton(
                    label = stringResource(R.string.detour_chip_fastest),
                    iconRes = R.drawable.ic_qu_switch_24dp,
                    active = false,
                    onClick = { onAction(MainAction.SelectFastestServer) },
                )
            }
        }
    }
    HorizontalDivider(thickness = 1.dp, color = colors.line)
}

@Composable
private fun SegmentTab(
    text: String,
    selected: Boolean,
    onClick: () -> Unit,
) {
    val colors = LocalDetourColors.current
    Box(
        modifier = Modifier
            .clip(RoundedCornerShape(3.dp))
            .background(if (selected) colors.accentSoft else Color.Transparent)
            .clickable(onClick = onClick)
            .padding(horizontal = 10.dp, vertical = 4.dp),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            text = text,
            fontFamily = FontFamily.Monospace,
            fontSize = 11.sp,
            fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Normal,
            color = if (selected) colors.accent else colors.textSecondary,
        )
    }
}

@Composable
private fun GraphiteQuickButton(
    label: String,
    iconRes: Int,
    active: Boolean,
    onClick: () -> Unit,
) {
    val colors = LocalDetourColors.current
    val shape = RoundedCornerShape(4.dp)
    Row(
        modifier = Modifier
            .clip(shape)
            .background(if (active) colors.accentSoft else colors.panel)
            .border(1.dp, if (active) colors.accent.copy(alpha = 0.55f) else colors.line, shape)
            .clickable(onClick = onClick)
            .padding(horizontal = 10.dp, vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(5.dp),
    ) {
        Icon(
            painter = painterResource(iconRes),
            contentDescription = null,
            tint = if (active) colors.accent else colors.textSecondary,
            modifier = Modifier.size(14.dp),
        )
        Text(
            text = label,
            fontSize = 12.sp,
            fontWeight = if (active) FontWeight.Medium else FontWeight.Normal,
            color = if (active) colors.accent else colors.textPrimary,
        )
    }
}

@Composable
private fun SignalPingBadge(delayMs: Long) {
    val colors = LocalDetourColors.current
    val (bars, tint) = when {
        delayMs <= 120L -> 4 to colors.success
        delayMs <= 250L -> 3 to colors.warn
        delayMs <= 500L -> 2 to colors.warn
        else -> 1 to colors.error
    }
    Row(
        verticalAlignment = Alignment.Bottom,
        horizontalArrangement = Arrangement.spacedBy(2.dp),
        modifier = Modifier
            .clip(RoundedCornerShape(4.dp))
            .background(colors.panelHeader)
            .border(1.dp, colors.line, RoundedCornerShape(4.dp))
            .padding(horizontal = 7.dp, vertical = 4.dp),
    ) {
        for (i in 1..4) {
            Box(
                modifier = Modifier
                    .width(3.dp)
                    .height((4 + i * 2).dp)
                    .background(if (i <= bars) tint else colors.line)
            )
        }
        Spacer(Modifier.width(4.dp))
        Text(
            text = "${delayMs}ms",
            fontFamily = FontFamily.Monospace,
            fontSize = 10.5.sp,
            color = tint,
        )
    }
}

/**
 * Helpful onboarding card shown when the user has not imported any VPN servers yet.
 */
@Composable
fun DetourEmptyServersCard(
    onImportClipboard: () -> Unit,
    onOpenDpiBypass: () -> Unit,
) {
    val colors = LocalDetourColors.current
    val shape = RoundedCornerShape(6.dp)
    Surface(
        color = colors.panel,
        shape = shape,
        border = BorderStroke(1.dp, colors.line),
        modifier = Modifier
            .fillMaxWidth()
            .padding(16.dp),
    ) {
        Column(modifier = Modifier.padding(16.dp)) {
            Text(
                text = stringResource(R.string.detour_empty_title),
                style = MaterialTheme.typography.titleMedium,
                color = colors.textPrimary,
            )
            Spacer(Modifier.height(6.dp))
            Text(
                text = stringResource(R.string.detour_empty_summary),
                style = MaterialTheme.typography.bodySmall,
                color = colors.textSecondary,
            )
            Spacer(Modifier.height(12.dp))
            Button(
                onClick = onImportClipboard,
                shape = RoundedCornerShape(5.dp),
                colors = ButtonDefaults.buttonColors(containerColor = colors.accent, contentColor = colors.onAccent),
                modifier = Modifier.fillMaxWidth(),
            ) {
                Text(stringResource(R.string.detour_empty_import_clipboard))
            }
            Spacer(Modifier.height(8.dp))
            OutlinedButton(
                onClick = onOpenDpiBypass,
                shape = RoundedCornerShape(5.dp),
                border = BorderStroke(1.dp, colors.line),
                modifier = Modifier.fillMaxWidth(),
            ) {
                Text(stringResource(R.string.detour_empty_open_byedpi))
            }
        }
    }
}
/**
 * Unobtrusive Graphite banner offering one-tap import when a VPN link or provider deep-link
 * is present in the clipboard.
 */
@Composable
fun DetourClipboardBanner(
    candidate: ProviderLinks.ClipboardCandidate,
    onImport: () -> Unit,
    onDismiss: () -> Unit,
) {
    val colors = LocalDetourColors.current
    val shape = RoundedCornerShape(5.dp)
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .background(colors.background)
            .padding(horizontal = 12.dp, vertical = 6.dp)
            .clip(shape)
            .background(colors.panel)
            .border(1.dp, colors.accent.copy(alpha = 0.5f), shape)
            .padding(horizontal = 12.dp, vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.SpaceBetween,
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = stringResource(
                    if (candidate.kind == ProviderLinks.CandidateKind.SUBSCRIPTION_LINK) {
                        R.string.detour_clip_sub_title
                    } else {
                        R.string.detour_clip_server_title
                    }
                ),
                style = MaterialTheme.typography.labelLarge,
                color = colors.textPrimary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            Text(
                text = if (candidate.count > 1) {
                    "${candidate.preview} (+${candidate.count - 1})"
                } else {
                    candidate.preview
                },
                fontFamily = FontFamily.Monospace,
                fontSize = 11.sp,
                color = colors.accent,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
        Spacer(Modifier.width(8.dp))
        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(6.dp),
        ) {
            Box(
                modifier = Modifier
                    .clip(RoundedCornerShape(4.dp))
                    .background(colors.accent)
                    .clickable(onClick = onImport)
                    .padding(horizontal = 10.dp, vertical = 6.dp),
            ) {
                Text(
                    text = stringResource(R.string.detour_clip_import),
                    fontFamily = FontFamily.Monospace,
                    fontSize = 11.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = colors.onAccent,
                )
            }
            Box(
                modifier = Modifier
                    .clip(RoundedCornerShape(4.dp))
                    .border(1.dp, colors.line, RoundedCornerShape(4.dp))
                    .clickable(onClick = onDismiss)
                    .padding(horizontal = 8.dp, vertical = 6.dp),
            ) {
                Text(
                    text = "×",
                    fontSize = 13.sp,
                    color = colors.textSecondary,
                )
            }
        }
    }
}

@Composable
fun DetourUpdateBanner(
    latestVersion: String,
    onOpenUpdate: () -> Unit,
    onDismiss: () -> Unit,
) {
    val colors = LocalDetourColors.current
    val shape = RoundedCornerShape(5.dp)
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .background(colors.background)
            .padding(horizontal = 12.dp, vertical = 4.dp)
            .clip(shape)
            .background(colors.panel)
            .border(1.dp, colors.line, shape)
            .padding(horizontal = 12.dp, vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.SpaceBetween,
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = stringResource(R.string.detour_update_banner_title, latestVersion),
                style = MaterialTheme.typography.labelLarge,
                color = colors.textPrimary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            Text(
                text = stringResource(R.string.detour_update_banner_subtitle),
                fontFamily = FontFamily.Monospace,
                fontSize = 11.sp,
                color = colors.textSecondary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
        Spacer(Modifier.width(8.dp))
        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(6.dp),
        ) {
            Box(
                modifier = Modifier
                    .clip(RoundedCornerShape(4.dp))
                    .background(colors.accent)
                    .clickable(onClick = onOpenUpdate)
                    .padding(horizontal = 10.dp, vertical = 6.dp),
            ) {
                Text(
                    text = stringResource(R.string.detour_update_banner_action),
                    fontFamily = FontFamily.Monospace,
                    fontSize = 11.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = colors.onAccent,
                )
            }
            Box(
                modifier = Modifier
                    .clip(RoundedCornerShape(4.dp))
                    .border(1.dp, colors.line, RoundedCornerShape(4.dp))
                    .clickable(onClick = onDismiss)
                    .padding(horizontal = 8.dp, vertical = 6.dp),
            ) {
                Text(
                    text = "×",
                    fontSize = 13.sp,
                    color = colors.textSecondary,
                )
            }
        }
    }
}