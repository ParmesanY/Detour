package com.v2ray.ang.ui.detour

import android.os.Bundle
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.lifecycleScope
import com.v2ray.ang.R
import com.v2ray.ang.detour.ByeDpiConfig
import com.v2ray.ang.detour.ByeDpiManager
import com.v2ray.ang.detour.ByeDpiMode
import com.v2ray.ang.extension.toastSuccess
import com.v2ray.ang.handler.SettingsChangeManager
import com.v2ray.ang.ui.base.BaseComponentActivity
import com.v2ray.ang.ui.compose.AppDivider
import com.v2ray.ang.ui.compose.AppTopBar
import com.v2ray.ang.ui.compose.ItemDivider
import com.v2ray.ang.ui.compose.NavigationBarsSpacer
import com.v2ray.ang.ui.compose.verticalScrollbar
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * DPI bypass settings: built-in ByeDPI (without root) for YouTube/Discord/social sites or
 * server-less bypass mode, strategy auto-picker, and Xray TLS fragmentation presets.
 */
class DpiBypassActivity : BaseComponentActivity() {

    private var mode by mutableStateOf(ByeDpiConfig.mode())
    private var selectedPreset by mutableStateOf(ByeDpiConfig.presetId())
    private var customArgs by mutableStateOf(ByeDpiConfig.customArgs())
    private var fragmentPreset by mutableStateOf(ByeDpiConfig.detectFragmentPresetId())
    private var binaryAvailable by mutableStateOf(false)
    private var testing by mutableStateOf(false)
    private var testSummary by mutableStateOf<String?>(null)
    private val probeResults = mutableStateMapOf<String, ByeDpiManager.ProbeResult>()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        binaryAvailable = ByeDpiManager.isBinaryAvailable(applicationContext)
    }

    private fun updateMode(newMode: ByeDpiMode) {
        mode = newMode
        ByeDpiConfig.setMode(newMode)
        SettingsChangeManager.makeRestartService()
    }

    private fun updatePreset(presetId: String) {
        selectedPreset = presetId
        ByeDpiConfig.setPresetId(presetId)
        SettingsChangeManager.makeRestartService()
    }

    private fun saveCustomArgs(raw: String) {
        customArgs = raw
        ByeDpiConfig.setCustomArgs(raw)
        if (selectedPreset == ByeDpiConfig.PRESET_CUSTOM) {
            SettingsChangeManager.makeRestartService()
        }
    }

    private fun updateFragmentPreset(presetId: String) {
        fragmentPreset = presetId
        ByeDpiConfig.applyFragmentPreset(presetId)
        SettingsChangeManager.makeRestartService()
    }

    private fun runAutoTest() {
        if (testing || !binaryAvailable) return
        testing = true
        testSummary = null
        probeResults.clear()

        lifecycleScope.launch {
            var bestId: String? = null
            var bestLatency = Long.MAX_VALUE
            try {
                for (preset in ByeDpiConfig.PRESETS) {
                    val result = withContext(Dispatchers.IO) {
                        ByeDpiManager.probeStrategy(applicationContext, preset.args)
                    }
                    probeResults[preset.id] = result
                    if (result.ok && result.latencyMs in 1 until bestLatency) {
                        bestLatency = result.latencyMs
                        bestId = preset.id
                    }
                }
                val custom = customArgs.trim()
                if (custom.isNotEmpty()) {
                    val customRes = withContext(Dispatchers.IO) {
                        ByeDpiManager.probeStrategy(applicationContext, custom)
                    }
                    probeResults[ByeDpiConfig.PRESET_CUSTOM] = customRes
                    if (customRes.ok && customRes.latencyMs in 1 until bestLatency) {
                        bestLatency = customRes.latencyMs
                        bestId = ByeDpiConfig.PRESET_CUSTOM
                    }
                }
                if (bestId != null) {
                    updatePreset(bestId)
                    testSummary = getString(R.string.detour_dpi_test_found, bestLatency)
                    toastSuccess(R.string.detour_dpi_test_applied)
                } else {
                    testSummary = getString(R.string.detour_dpi_test_none)
                }
            } finally {
                testing = false
            }
        }
    }

    @Composable
    override fun ScreenContent() {
        val scrollState = rememberScrollState()
        Scaffold(
            contentWindowInsets = WindowInsets(0),
            topBar = {
                AppTopBar(
                    title = stringResource(R.string.detour_dpi_title),
                    onBackClick = { finish() },
                    isLoading = testing,
                )
            },
        ) { paddingValues ->
            Column(
                modifier = Modifier
                    .fillMaxSize()
                    .padding(paddingValues)
                    .verticalScroll(scrollState)
                    .verticalScrollbar(scrollState)
                    .padding(bottom = 16.dp),
            ) {
                Surface(
                    color = if (binaryAvailable) {
                        MaterialTheme.colorScheme.secondaryContainer
                    } else {
                        MaterialTheme.colorScheme.errorContainer
                    },
                    shape = MaterialTheme.shapes.medium,
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(horizontal = 16.dp, vertical = 12.dp),
                ) {
                    Column(modifier = Modifier.padding(14.dp)) {
                        Text(
                            text = stringResource(
                                if (binaryAvailable) R.string.detour_dpi_ready_title
                                else R.string.detour_dpi_missing_title
                            ),
                            style = MaterialTheme.typography.titleSmall,
                        )
                        Spacer(Modifier.height(4.dp))
                        Text(
                            text = stringResource(
                                if (binaryAvailable) R.string.detour_dpi_ready_summary
                                else R.string.detour_dpi_missing_summary
                            ),
                            style = MaterialTheme.typography.bodySmall,
                        )
                    }
                }

                SectionHeader(stringResource(R.string.detour_dpi_mode_section))
                ModeOptionRow(
                    title = stringResource(R.string.detour_dpi_mode_off),
                    summary = stringResource(R.string.detour_dpi_mode_off_summary),
                    selected = mode == ByeDpiMode.OFF,
                    enabled = true,
                    onClick = { updateMode(ByeDpiMode.OFF) },
                )
                ItemDivider()
                ModeOptionRow(
                    title = stringResource(R.string.detour_dpi_mode_selective),
                    summary = stringResource(R.string.detour_dpi_mode_selective_summary),
                    selected = mode == ByeDpiMode.SELECTIVE,
                    enabled = binaryAvailable,
                    onClick = { updateMode(ByeDpiMode.SELECTIVE) },
                )
                ItemDivider()
                ModeOptionRow(
                    title = stringResource(R.string.detour_dpi_mode_standalone),
                    summary = stringResource(R.string.detour_dpi_mode_standalone_summary),
                    selected = mode == ByeDpiMode.STANDALONE,
                    enabled = binaryAvailable,
                    onClick = { updateMode(ByeDpiMode.STANDALONE) },
                )

                AppDivider()
                SectionHeader(stringResource(R.string.detour_dpi_strategy_section))

                ByeDpiConfig.PRESETS.forEach { preset ->
                    val probe = probeResults[preset.id]
                    PresetOptionRow(
                        title = presetLabel(preset.id),
                        subtitle = preset.args,
                        badge = probe?.let { formatProbeBadge(it) },
                        badgeOk = probe?.ok == true,
                        selected = selectedPreset == preset.id,
                        onClick = { updatePreset(preset.id) },
                    )
                    ItemDivider()
                }

                val customProbe = probeResults[ByeDpiConfig.PRESET_CUSTOM]
                PresetOptionRow(
                    title = stringResource(R.string.detour_dpi_preset_custom),
                    subtitle = stringResource(R.string.detour_dpi_preset_custom_hint),
                    badge = customProbe?.let { formatProbeBadge(it) },
                    badgeOk = customProbe?.ok == true,
                    selected = selectedPreset == ByeDpiConfig.PRESET_CUSTOM,
                    onClick = { updatePreset(ByeDpiConfig.PRESET_CUSTOM) },
                )

                OutlinedTextField(
                    value = customArgs,
                    onValueChange = { saveCustomArgs(it) },
                    label = { Text(stringResource(R.string.detour_dpi_custom_label)) },
                    placeholder = { Text("--disorder 1 --auto=torst --tlsrec 1+s") },
                    singleLine = true,
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(horizontal = 16.dp, vertical = 8.dp),
                )

                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(horizontal = 16.dp, vertical = 6.dp),
                    verticalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    Button(
                        onClick = { runAutoTest() },
                        enabled = binaryAvailable && !testing,
                        modifier = Modifier.fillMaxWidth(),
                    ) {
                        Text(
                            stringResource(
                                if (testing) R.string.detour_dpi_testing
                                else R.string.detour_dpi_auto_pick
                            )
                        )
                    }
                    testSummary?.let { msg ->
                        Text(
                            text = msg,
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                }

                AppDivider()
                SectionHeader(stringResource(R.string.detour_frag_section))
                Text(
                    text = stringResource(R.string.detour_frag_summary),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.padding(horizontal = 16.dp, vertical = 4.dp),
                )

                ByeDpiConfig.FRAGMENT_PRESETS.forEach { fp ->
                    ModeOptionRow(
                        title = fragmentLabel(fp.id),
                        summary = if (fp.enabled) {
                            "packets=${fp.packets}, length=${fp.length}, interval=${fp.interval}"
                        } else {
                            stringResource(R.string.detour_frag_off_summary)
                        },
                        selected = fragmentPreset == fp.id,
                        enabled = true,
                        onClick = { updateFragmentPreset(fp.id) },
                    )
                    ItemDivider()
                }

                Spacer(Modifier.height(8.dp))
                OutlinedButton(
                    onClick = { finish() },
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(horizontal = 16.dp),
                ) {
                    Text(stringResource(R.string.detour_pause_apply_hint))
                }
                NavigationBarsSpacer()
            }
        }
    }

    @Composable
    private fun presetLabel(id: String): String = when (id) {
        ByeDpiConfig.PRESET_AUTO -> stringResource(R.string.detour_dpi_preset_auto)
        ByeDpiConfig.PRESET_YT_DISCORD -> stringResource(R.string.detour_dpi_preset_yt_discord)
        ByeDpiConfig.PRESET_MOBILE -> stringResource(R.string.detour_dpi_preset_mobile)
        ByeDpiConfig.PRESET_TLS_SOFT -> stringResource(R.string.detour_dpi_preset_tls_soft)
        else -> stringResource(R.string.detour_dpi_preset_custom)
    }

    @Composable
    private fun fragmentLabel(id: String): String = when (id) {
        ByeDpiConfig.FRAG_OFF -> stringResource(R.string.detour_frag_off)
        ByeDpiConfig.FRAG_SOFT -> stringResource(R.string.detour_frag_soft)
        ByeDpiConfig.FRAG_TSPU -> stringResource(R.string.detour_frag_tspu)
        ByeDpiConfig.FRAG_MOBILE -> stringResource(R.string.detour_frag_mobile)
        else -> id
    }

    @Composable
    private fun formatProbeBadge(result: ByeDpiManager.ProbeResult): String =
        if (result.ok) "${result.latencyMs} ms"
        else stringResource(R.string.detour_dpi_test_fail)
}

@Composable
private fun SectionHeader(title: String) {
    Text(
        text = title,
        style = MaterialTheme.typography.titleSmall,
        color = MaterialTheme.colorScheme.primary,
        modifier = Modifier.padding(start = 16.dp, end = 16.dp, top = 12.dp, bottom = 4.dp),
    )
}

@Composable
private fun ModeOptionRow(
    title: String,
    summary: String,
    selected: Boolean,
    enabled: Boolean,
    onClick: () -> Unit,
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clickable(enabled = enabled, onClick = onClick)
            .padding(horizontal = 12.dp, vertical = 10.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        RadioButton(selected = selected, onClick = if (enabled) onClick else null, enabled = enabled)
        Spacer(Modifier.width(8.dp))
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = title,
                style = MaterialTheme.typography.bodyLarge,
                color = if (enabled) MaterialTheme.colorScheme.onSurface
                else MaterialTheme.colorScheme.onSurfaceVariant,
            )
            Text(
                text = summary,
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
    }
}

@Composable
private fun PresetOptionRow(
    title: String,
    subtitle: String,
    badge: String?,
    badgeOk: Boolean,
    selected: Boolean,
    onClick: () -> Unit,
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clickable(onClick = onClick)
            .padding(horizontal = 12.dp, vertical = 10.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        RadioButton(selected = selected, onClick = onClick)
        Spacer(Modifier.width(8.dp))
        Column(modifier = Modifier.weight(1f)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    text = title,
                    style = MaterialTheme.typography.bodyLarge,
                    modifier = Modifier.weight(1f),
                )
                if (badge != null) {
                    Surface(
                        color = if (badgeOk) MaterialTheme.colorScheme.primaryContainer
                        else MaterialTheme.colorScheme.errorContainer,
                        shape = MaterialTheme.shapes.small,
                    ) {
                        Text(
                            text = badge,
                            style = MaterialTheme.typography.labelSmall,
                            modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp),
                        )
                    }
                }
            }
            Text(
                text = subtitle,
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
    }
}