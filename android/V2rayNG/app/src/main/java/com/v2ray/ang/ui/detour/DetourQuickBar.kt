package com.v2ray.ang.ui.detour

import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.material3.AssistChip
import androidx.compose.material3.AssistChipDefaults
import androidx.compose.material3.Button
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.v2ray.ang.R
import com.v2ray.ang.detour.ByeDpiConfig
import com.v2ray.ang.detour.ByeDpiMode
import com.v2ray.ang.detour.QuickRules
import com.v2ray.ang.detour.SensitiveApps
import com.v2ray.ang.ui.compose.AppDivider
import com.v2ray.ang.ui.main.MainDestination

/**
 * Compact quick-access strip at the top of the main screen: shows active Detour protections
 * (bank pause, ByeDPI mode, VPN self-check & diagnostics) with one-tap navigation.
 */
@Composable
fun DetourQuickBar(
    isRunning: Boolean,
    hasServers: Boolean,
    onNavigate: (MainDestination) -> Unit,
    onTestFastest: () -> Unit,
) {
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
    val scroll = rememberScrollState()

    val dpiLabel = when (byeDpiMode) {
        ByeDpiMode.OFF -> stringResource(R.string.detour_chip_dpi_off)
        ByeDpiMode.SELECTIVE -> stringResource(R.string.detour_chip_dpi_selective)
        ByeDpiMode.STANDALONE -> stringResource(R.string.detour_chip_dpi_standalone)
    }

    val pauseLabel = stringResource(
        if (pauseOn) R.string.detour_chip_pause_on else R.string.detour_chip_pause_off
    )

    Column(modifier = Modifier.fillMaxWidth()) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .horizontalScroll(scroll)
                .padding(horizontal = 12.dp, vertical = 6.dp),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            AssistChip(
                onClick = { onNavigate(MainDestination.DpiBypass) },
                label = { Text(dpiLabel) },
                leadingIcon = {
                    Icon(
                        painter = painterResource(R.drawable.ic_flash_on_24dp),
                        contentDescription = null,
                        modifier = Modifier.size(16.dp),
                    )
                },
                colors = if (byeDpiMode != ByeDpiMode.OFF) {
                    AssistChipDefaults.assistChipColors(
                        containerColor = MaterialTheme.colorScheme.secondaryContainer,
                        labelColor = MaterialTheme.colorScheme.onSecondaryContainer,
                    )
                } else {
                    AssistChipDefaults.assistChipColors()
                },
            )

            AssistChip(
                onClick = { onNavigate(MainDestination.VpnPause) },
                label = { Text(pauseLabel) },
                leadingIcon = {
                    Icon(
                        painter = painterResource(R.drawable.ic_privacy_24dp),
                        contentDescription = null,
                        modifier = Modifier.size(16.dp),
                    )
                },
                colors = if (pauseOn) {
                    AssistChipDefaults.assistChipColors(
                        containerColor = MaterialTheme.colorScheme.primaryContainer,
                        labelColor = MaterialTheme.colorScheme.onPrimaryContainer,
                    )
                } else {
                    AssistChipDefaults.assistChipColors()
                },
            )

            AssistChip(
                onClick = { onNavigate(MainDestination.QuickRules) },
                label = {
                    Text(
                        if (quickRulesCount > 0) stringResource(R.string.detour_chip_rules_count, quickRulesCount)
                        else stringResource(R.string.detour_chip_rules)
                    )
                },
                leadingIcon = {
                    Icon(
                        painter = painterResource(R.drawable.ic_routing_24dp),
                        contentDescription = null,
                        modifier = Modifier.size(16.dp),
                    )
                },
                colors = if (quickRulesCount > 0) {
                    AssistChipDefaults.assistChipColors(
                        containerColor = MaterialTheme.colorScheme.tertiaryContainer,
                        labelColor = MaterialTheme.colorScheme.onTertiaryContainer,
                    )
                } else {
                    AssistChipDefaults.assistChipColors()
                },
            )

            AssistChip(
                onClick = { onNavigate(MainDestination.VpnCheck) },
                label = { Text(stringResource(R.string.detour_chip_check)) },
                leadingIcon = {
                    Icon(
                        painter = painterResource(R.drawable.ic_lock_24dp),
                        contentDescription = null,
                        modifier = Modifier.size(16.dp),
                    )
                },
            )

            if (hasServers) {
                AssistChip(
                    onClick = onTestFastest,
                    label = { Text(stringResource(R.string.detour_chip_fastest)) },
                    leadingIcon = {
                        Icon(
                            painter = painterResource(R.drawable.ic_qu_switch_24dp),
                            contentDescription = null,
                            modifier = Modifier.size(16.dp),
                        )
                    },
                )
            }
        }
        if (isRunning && byeDpiMode == ByeDpiMode.STANDALONE) {
            Surface(
                color = MaterialTheme.colorScheme.secondaryContainer,
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 12.dp, vertical = 2.dp),
                shape = MaterialTheme.shapes.small,
            ) {
                Text(
                    text = stringResource(R.string.detour_banner_byedpi_standalone_running),
                    style = MaterialTheme.typography.labelMedium,
                    color = MaterialTheme.colorScheme.onSecondaryContainer,
                    modifier = Modifier.padding(horizontal = 12.dp, vertical = 6.dp),
                )
            }
        }
        AppDivider()
    }
}

/**
 * Helpful onboarding card shown when the user has not imported any VPN servers yet:
 * offers importing a subscription/clipboard key or starting server-less ByeDPI right away.
 */
@Composable
fun DetourEmptyServersCard(
    onImportClipboard: () -> Unit,
    onOpenDpiBypass: () -> Unit,
) {
    Surface(
        color = MaterialTheme.colorScheme.surfaceVariant,
        shape = MaterialTheme.shapes.medium,
        modifier = Modifier
            .fillMaxWidth()
            .padding(16.dp),
    ) {
        Column(modifier = Modifier.padding(16.dp)) {
            Text(
                text = stringResource(R.string.detour_empty_title),
                style = MaterialTheme.typography.titleMedium,
            )
            Spacer(Modifier.height(6.dp))
            Text(
                text = stringResource(R.string.detour_empty_summary),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            Spacer(Modifier.height(12.dp))
            Button(
                onClick = onImportClipboard,
                modifier = Modifier.fillMaxWidth(),
            ) {
                Text(stringResource(R.string.detour_empty_import_clipboard))
            }
            Spacer(Modifier.height(8.dp))
            OutlinedButton(
                onClick = onOpenDpiBypass,
                modifier = Modifier.fillMaxWidth(),
            ) {
                Text(stringResource(R.string.detour_empty_open_byedpi))
            }
        }
    }
}