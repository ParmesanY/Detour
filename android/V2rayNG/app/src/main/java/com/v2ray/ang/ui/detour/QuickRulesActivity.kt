package com.v2ray.ang.ui.detour

import android.os.Bundle
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import com.v2ray.ang.R
import com.v2ray.ang.detour.ByeDpiManager
import com.v2ray.ang.detour.CustomSiteRule
import com.v2ray.ang.detour.QuickRules
import com.v2ray.ang.detour.SiteAction
import com.v2ray.ang.extension.toastError
import com.v2ray.ang.extension.toastSuccess
import com.v2ray.ang.handler.SettingsChangeManager
import com.v2ray.ang.ui.base.BaseComponentActivity
import com.v2ray.ang.ui.compose.AppDivider
import com.v2ray.ang.ui.compose.AppTopBar
import com.v2ray.ang.ui.compose.ItemDivider
import com.v2ray.ang.ui.compose.NavigationBarsSpacer
import com.v2ray.ang.ui.compose.verticalScrollbar

/**
 * Per-site & per-service routing screen (VPN / ByeDPI / Direct / Block) without editing JSON.
 */
class QuickRulesActivity : BaseComponentActivity() {

    private var overrides by mutableStateOf<Map<String, SiteAction>>(emptyMap())
    private var customRules by mutableStateOf<List<CustomSiteRule>>(emptyList())
    private var domainInput by mutableStateOf("")
    private var newRuleAction by mutableStateOf(SiteAction.VPN)
    private var byeDpiAvailable by mutableStateOf(false)
    private var adBlockEnabled by mutableStateOf(false)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        byeDpiAvailable = ByeDpiManager.isBinaryAvailable(applicationContext)
        reloadState()
    }

    private fun reloadState() {
        overrides = QuickRules.serviceOverrides()
        customRules = QuickRules.customRules()
        adBlockEnabled = QuickRules.isAdBlockEnabled()
    }

    private fun toggleAdBlock(enabled: Boolean) {
        QuickRules.setAdBlockEnabled(enabled)
        adBlockEnabled = enabled
        SettingsChangeManager.makeRestartService()
    }

    private fun setServiceAction(serviceId: String, action: SiteAction) {
        QuickRules.setServiceOverride(serviceId, action)
        reloadState()
        SettingsChangeManager.makeRestartService()
    }

    private fun addCustomDomain() {
        val ok = QuickRules.addOrUpdateCustomRule(domainInput, newRuleAction)
        if (ok) {
            domainInput = ""
            reloadState()
            SettingsChangeManager.makeRestartService()
            toastSuccess(R.string.detour_rules_added)
        } else {
            toastError(R.string.detour_rules_invalid_domain)
        }
    }

    private fun deleteCustomDomain(domain: String) {
        QuickRules.removeCustomRule(domain)
        reloadState()
        SettingsChangeManager.makeRestartService()
    }

    @Composable
    override fun ScreenContent() {
        val scroll = rememberScrollState()
        Scaffold(
            contentWindowInsets = WindowInsets(0),
            topBar = {
                AppTopBar(
                    title = stringResource(R.string.detour_rules_title),
                    onBackClick = { finish() },
                )
            },
        ) { paddingValues ->
            Column(
                modifier = Modifier
                    .fillMaxSize()
                    .padding(paddingValues)
                    .verticalScroll(scroll)
                    .verticalScrollbar(scroll)
                    .padding(bottom = 16.dp),
            ) {
                Surface(
                    color = MaterialTheme.colorScheme.surfaceVariant,
                    shape = MaterialTheme.shapes.medium,
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(horizontal = 16.dp, vertical = 12.dp),
                ) {
                    Text(
                        text = stringResource(R.string.detour_rules_subtitle),
                        style = MaterialTheme.typography.bodySmall,
                        modifier = Modifier.padding(14.dp),
                    )
                }

                // NetShield-style Ad & Tracker Blocker switch
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(horizontal = 16.dp, vertical = 10.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            text = stringResource(R.string.detour_adblock_title),
                            style = MaterialTheme.typography.titleSmall,
                        )
                        Text(
                            text = stringResource(R.string.detour_adblock_summary),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                    Switch(
                        checked = adBlockEnabled,
                        onCheckedChange = { toggleAdBlock(it) },
                    )
                }
                AppDivider()
                Spacer(Modifier.height(6.dp))

                // Add custom site card
                Text(
                    text = stringResource(R.string.detour_rules_custom_section),
                    style = MaterialTheme.typography.titleSmall,
                    color = MaterialTheme.colorScheme.primary,
                    modifier = Modifier.padding(horizontal = 16.dp, vertical = 4.dp),
                )
                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(horizontal = 16.dp, vertical = 6.dp),
                    verticalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    OutlinedTextField(
                        value = domainInput,
                        onValueChange = { domainInput = it },
                        label = { Text(stringResource(R.string.detour_rules_domain_label)) },
                        placeholder = { Text("example.com") },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth(),
                    )
                    val actionRowScroll = rememberScrollState()
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .horizontalScroll(actionRowScroll),
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        val selectable = listOf(SiteAction.VPN, SiteAction.BYEDPI, SiteAction.DIRECT, SiteAction.BLOCK)
                        selectable.forEach { act ->
                            if (act != SiteAction.BYEDPI || byeDpiAvailable) {
                                FilterChip(
                                    selected = newRuleAction == act,
                                    onClick = { newRuleAction = act },
                                    label = { Text(actionLabel(act)) },
                                )
                            }
                        }
                    }
                    Button(
                        onClick = { addCustomDomain() },
                        enabled = domainInput.isNotBlank(),
                        modifier = Modifier.fillMaxWidth(),
                    ) {
                        Text(stringResource(R.string.detour_rules_add_btn))
                    }
                }

                if (customRules.isNotEmpty()) {
                    customRules.forEach { rule ->
                        val act = SiteAction.fromKey(rule.action)
                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .padding(start = 16.dp, end = 8.dp, top = 6.dp, bottom = 6.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Column(modifier = Modifier.weight(1f)) {
                                Text(text = rule.domain, style = MaterialTheme.typography.bodyLarge)
                                Text(
                                    text = actionLabel(act),
                                    style = MaterialTheme.typography.bodySmall,
                                    color = MaterialTheme.colorScheme.primary,
                                )
                            }
                            IconButton(onClick = { deleteCustomDomain(rule.domain) }) {
                                Icon(
                                    painter = painterResource(R.drawable.ic_delete_24dp),
                                    contentDescription = stringResource(R.string.detour_rules_delete),
                                )
                            }
                        }
                        ItemDivider()
                    }
                }

                AppDivider()
                Text(
                    text = stringResource(R.string.detour_rules_services_section),
                    style = MaterialTheme.typography.titleSmall,
                    color = MaterialTheme.colorScheme.primary,
                    modifier = Modifier.padding(start = 16.dp, end = 16.dp, top = 12.dp, bottom = 4.dp),
                )

                QuickRules.SERVICES.forEach { svc ->
                    val current = overrides[svc.id] ?: SiteAction.DEFAULT
                    Column(
                        modifier = Modifier
                            .fillMaxWidth()
                            .padding(horizontal = 16.dp, vertical = 10.dp),
                    ) {
                        Text(
                            text = serviceLabel(svc.id),
                            style = MaterialTheme.typography.titleSmall,
                        )
                        Text(
                            text = svc.domains.take(3).joinToString(", "),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                        Spacer(Modifier.height(6.dp))
                        val chipScroll = rememberScrollState()
                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .horizontalScroll(chipScroll),
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                        ) {
                            SiteAction.entries.forEach { act ->
                                if (act != SiteAction.BYEDPI || byeDpiAvailable) {
                                    FilterChip(
                                        selected = current == act,
                                        onClick = { setServiceAction(svc.id, act) },
                                        label = { Text(actionLabel(act)) },
                                    )
                                }
                            }
                        }
                    }
                    ItemDivider()
                }

                NavigationBarsSpacer()
            }
        }
    }

    @Composable
    private fun actionLabel(action: SiteAction): String = when (action) {
        SiteAction.DEFAULT -> stringResource(R.string.detour_rules_act_default)
        SiteAction.VPN -> stringResource(R.string.detour_rules_act_vpn)
        SiteAction.BYEDPI -> stringResource(R.string.detour_rules_act_byedpi)
        SiteAction.DIRECT -> stringResource(R.string.detour_rules_act_direct)
        SiteAction.BLOCK -> stringResource(R.string.detour_rules_act_block)
    }

    @Composable
    private fun serviceLabel(id: String): String = when (id) {
        QuickRules.SVC_YOUTUBE -> "YouTube"
        QuickRules.SVC_DISCORD -> "Discord"
        QuickRules.SVC_INSTAGRAM -> "Instagram / Meta"
        QuickRules.SVC_TWITTER -> "X (Twitter)"
        QuickRules.SVC_TELEGRAM -> "Telegram"
        QuickRules.SVC_MUSIC -> stringResource(R.string.detour_svc_music)
        QuickRules.SVC_VIDEO -> stringResource(R.string.detour_svc_video)
        QuickRules.SVC_GAMES -> stringResource(R.string.detour_svc_games)
        QuickRules.SVC_DEV -> stringResource(R.string.detour_svc_dev)
        QuickRules.SVC_RU_BANKS -> stringResource(R.string.detour_svc_ru_banks)
        else -> id
    }
}