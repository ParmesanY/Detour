package com.v2ray.ang.ui.detour

import android.os.Bundle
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
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.material3.Button
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.lifecycleScope
import com.v2ray.ang.R
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.rememberScrollState
import androidx.compose.material3.FilterChip
import com.v2ray.ang.detour.AppPresetCategory
import com.v2ray.ang.detour.AppPresets
import com.v2ray.ang.detour.SensitiveApps
import com.v2ray.ang.handler.SettingsChangeManager
import com.v2ray.ang.dto.AppInfo
import com.v2ray.ang.ui.base.BaseComponentActivity
import com.v2ray.ang.ui.compose.AppDivider
import com.v2ray.ang.ui.compose.AppListItem
import com.v2ray.ang.ui.compose.AppTopBar
import com.v2ray.ang.ui.compose.ItemDivider
import com.v2ray.ang.ui.compose.NavigationBarsBottomPadding
import com.v2ray.ang.ui.compose.verticalScrollbar
import com.v2ray.ang.util.AppManagerUtil
import com.v2ray.ang.util.LogUtil
import com.v2ray.ang.AppConfig
import kotlinx.coroutines.launch

/**
 * Detour: which apps make the VPN pause while they are on screen (and always bypass the tunnel).
 */
class VpnPauseActivity : BaseComponentActivity() {

    private var enabled by mutableStateOf(SensitiveApps.isPauseEnabled())
    private var hasAccess by mutableStateOf(false)
    private var loading by mutableStateOf(true)
    private var apps by mutableStateOf<List<AppInfo>>(emptyList())
    private var selected by mutableStateOf(SensitiveApps.selected())

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        lifecycleScope.launch {
            try {
                val initial = selected
                val list = AppManagerUtil.loadNetworkAppList(this@VpnPauseActivity)
                    .filter { it.packageName != packageName }
                    .filter { !it.isSystemApp || it.packageName in initial || SensitiveApps.SUGGEST_NAME.containsMatchIn(it.appName) }
                // Selected first, then likely candidates by name, then the rest; order fixed while the screen is open.
                apps = list.sortedWith(
                    compareBy<AppInfo>(
                        { it.packageName !in initial },
                        { !SensitiveApps.SUGGEST_NAME.containsMatchIn(it.appName) },
                        { it.appName.lowercase() }
                    )
                )
            } catch (e: Exception) {
                LogUtil.e(AppConfig.TAG, "Detour pause: failed to load apps", e)
            } finally {
                loading = false
            }
        }
    }

    override fun onResume() {
        super.onResume()
        hasAccess = SensitiveApps.hasUsageAccess(this)
    }

    @Composable
    override fun ScreenContent() {
        VpnPauseScreen(
            enabled = enabled,
            hasAccess = hasAccess,
            loading = loading,
            apps = apps,
            selected = selected,
            onBackClick = { finish() },
            onEnabledChange = {
                enabled = it
                SensitiveApps.setPauseEnabled(it)
            },
            onGrantAccess = {
                try {
                    startActivity(SensitiveApps.usageAccessSettingsIntent())
                } catch (e: Exception) {
                    LogUtil.e(AppConfig.TAG, "Detour pause: no usage access settings screen", e)
                }
            },
            onToggleApp = { pkg ->
                selected = if (pkg in selected) selected - pkg else selected + pkg
                SensitiveApps.setSelected(selected)
                SettingsChangeManager.makeRestartService()
            },
            onTogglePreset = { category ->
                val installed = apps.mapTo(mutableSetOf()) { it.packageName }
                selected = AppPresets.toggleCategory(selected, category, installed)
                SensitiveApps.setSelected(selected)
                SettingsChangeManager.makeRestartService()
            },
        )
    }
}

@Composable
private fun VpnPauseScreen(
    enabled: Boolean,
    hasAccess: Boolean,
    loading: Boolean,
    apps: List<AppInfo>,
    selected: Set<String>,
    onBackClick: () -> Unit,
    onEnabledChange: (Boolean) -> Unit,
    onGrantAccess: () -> Unit,
    onToggleApp: (String) -> Unit,
    onTogglePreset: (AppPresetCategory) -> Unit,
) {
    var showSearch by rememberSaveable { mutableStateOf(false) }
    var query by rememberSaveable { mutableStateOf("") }
    var showWorkProfileTip by rememberSaveable { mutableStateOf(false) }
    val listState = rememberLazyListState()
    val installedPackages = remember(apps) { apps.mapTo(mutableSetOf()) { it.packageName } }
    val shown = remember(apps, query) {
        if (query.isBlank()) apps
        else apps.filter { it.appName.contains(query, ignoreCase = true) || it.packageName.contains(query, ignoreCase = true) }
    }

    Scaffold(
        contentWindowInsets = WindowInsets(0),
        topBar = {
            AppTopBar(
                title = stringResource(R.string.detour_pause_title),
                onBackClick = onBackClick,
                isLoading = loading,
                isSearchActive = showSearch,
                searchQuery = query,
                onSearchQueryChange = { query = it },
                onSearchClose = {
                    query = ""
                    showSearch = false
                },
                searchPlaceholder = stringResource(R.string.menu_item_search),
                actions = {
                    if (!showSearch) {
                        IconButton(onClick = { showSearch = true }) {
                            Icon(
                                painterResource(R.drawable.ic_search_24dp),
                                contentDescription = stringResource(R.string.acc_search)
                            )
                        }
                    }
                }
            )
        }
    ) { innerPadding ->
        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(innerPadding)
        ) {
            Surface(modifier = Modifier.fillMaxWidth(), color = MaterialTheme.colorScheme.surface) {
                Column(modifier = Modifier.padding(horizontal = 16.dp, vertical = 12.dp)) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Text(
                            text = stringResource(R.string.detour_pause_enable),
                            style = MaterialTheme.typography.titleSmall,
                            modifier = Modifier.weight(1f)
                        )
                        Spacer(modifier = Modifier.width(8.dp))
                        Switch(checked = enabled, onCheckedChange = onEnabledChange)
                    }
                    Spacer(modifier = Modifier.height(6.dp))
                    Text(
                        text = stringResource(R.string.detour_pause_summary),
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                    Spacer(modifier = Modifier.height(6.dp))
                    Text(
                        text = stringResource(
                            if (showWorkProfileTip) R.string.detour_work_profile_hide
                            else R.string.detour_work_profile_show
                        ),
                        style = MaterialTheme.typography.labelMedium,
                        color = MaterialTheme.colorScheme.primary,
                        modifier = Modifier.clickable { showWorkProfileTip = !showWorkProfileTip },
                    )
                    if (showWorkProfileTip) {
                        Spacer(modifier = Modifier.height(4.dp))
                        Text(
                            text = stringResource(R.string.detour_work_profile_guide),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                    if (installedPackages.isNotEmpty()) {
                        Spacer(modifier = Modifier.height(8.dp))
                        val chipScroll = rememberScrollState()
                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .horizontalScroll(chipScroll),
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                        ) {
                            AppPresets.PAUSE_CATEGORIES.forEach { category ->
                                val count = AppPresets.installedInCategory(category, installedPackages).size
                                if (count > 0) {
                                    val isAll = AppPresets.isCategoryFullySelected(selected, category, installedPackages)
                                    val label = when (category) {
                                        AppPresetCategory.BANKS -> stringResource(R.string.detour_preset_banks)
                                        AppPresetCategory.GOVERNMENT -> stringResource(R.string.detour_preset_gov)
                                        AppPresetCategory.MARKETPLACES -> stringResource(R.string.detour_preset_marketplaces)
                                        else -> category.id
                                    }
                                    FilterChip(
                                        selected = isAll,
                                        onClick = { onTogglePreset(category) },
                                        label = { Text("$label ($count)") },
                                    )
                                }
                            }
                        }
                    }
                    if (enabled) {
                        Spacer(modifier = Modifier.height(10.dp))
                        if (hasAccess) {
                            Text(
                                text = stringResource(R.string.detour_pause_access_ok),
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.primary
                            )
                        } else {
                            Text(
                                text = stringResource(R.string.detour_pause_access_needed),
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.error
                            )
                            Spacer(modifier = Modifier.height(6.dp))
                            Row(horizontalArrangement = Arrangement.Start) {
                                Button(onClick = onGrantAccess) {
                                    Text(stringResource(R.string.detour_pause_access_grant))
                                }
                            }
                        }
                    }
                    Spacer(modifier = Modifier.height(6.dp))
                    Text(
                        text = stringResource(R.string.detour_pause_apply_hint),
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                }
            }
            AppDivider()

            LazyColumn(
                state = listState,
                modifier = Modifier
                    .fillMaxSize()
                    .verticalScrollbar(listState),
                contentPadding = NavigationBarsBottomPadding()
            ) {
                items(items = shown, key = { it.packageName }) { app ->
                    AppListItem(
                        appName = app.appName,
                        packageName = app.packageName,
                        icon = null,
                        checked = app.packageName in selected,
                        onCheckedChange = { onToggleApp(app.packageName) }
                    )
                    ItemDivider()
                }
            }
        }
    }
}
