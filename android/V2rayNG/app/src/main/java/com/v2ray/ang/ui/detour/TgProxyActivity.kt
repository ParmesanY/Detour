package com.v2ray.ang.ui.detour

import android.content.Intent
import android.net.Uri
import android.os.Bundle
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.v2ray.ang.R
import com.v2ray.ang.detour.TgWsProxyCrypto
import com.v2ray.ang.detour.TgWsProxyServer
import com.v2ray.ang.extension.toTrafficString
import com.v2ray.ang.extension.toastError
import com.v2ray.ang.extension.toastSuccess
import com.v2ray.ang.service.TgWsProxyService
import com.v2ray.ang.ui.base.BaseComponentActivity
import com.v2ray.ang.ui.compose.AppDivider
import com.v2ray.ang.ui.compose.AppTopBar
import com.v2ray.ang.ui.compose.LocalDetourColors
import com.v2ray.ang.ui.compose.NavigationBarsSpacer
import com.v2ray.ang.ui.compose.verticalScrollbar
import com.v2ray.ang.util.Utils

/**
 * Built-in local Telegram MTProto-over-WebSocket proxy screen: start/stop background proxy,
 * apply in Telegram / AyuGram with one tap, toggle SNI fronting, or configure a CF Worker.
 */
class TgProxyActivity : BaseComponentActivity() {

    private var portInput by mutableStateOf(TgWsProxyServer.savedPort().toString())
    private var secretHex by mutableStateOf(TgWsProxyServer.getOrCreateSecretHex())
    private var frontingEnabled by mutableStateOf(TgWsProxyServer.isFrontingEnabled())
    private var workerDomain by mutableStateOf(TgWsProxyServer.customWorkerDomain())

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        portInput = TgWsProxyServer.savedPort().toString()
        secretHex = TgWsProxyServer.getOrCreateSecretHex()
        frontingEnabled = TgWsProxyServer.isFrontingEnabled()
        workerDomain = TgWsProxyServer.customWorkerDomain()
    }

    private fun toggleProxy(currentlyRunning: Boolean) {
        if (currentlyRunning) {
            TgWsProxyService.stop(this)
            return
        }
        val port = portInput.trim().toIntOrNull()
        if (port == null || port !in 1024..65535) {
            toastError(R.string.detour_tgproxy_invalid_port)
            return
        }
        TgWsProxyServer.setPort(port)
        TgWsProxyServer.setFrontingEnabled(frontingEnabled)
        TgWsProxyServer.setCustomWorkerDomain(workerDomain)
        TgWsProxyService.start(this)
    }

    private fun openInTelegram(port: Int) {
        if (!TgWsProxyServer.isRunning()) {
            toggleProxy(false)
        }
        val tgUri = TgWsProxyCrypto.buildTelegramLink(port, secretHex)
        val webUri = TgWsProxyCrypto.buildWebProxyLink(port, secretHex)
        try {
            startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(tgUri)))
        } catch (_: Exception) {
            try {
                startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(webUri)))
            } catch (_: Exception) {
                Utils.setClipboard(this, webUri)
                toastSuccess(R.string.detour_tgproxy_copied)
            }
        }
    }

    private fun copyLink(port: Int) {
        val webUri = TgWsProxyCrypto.buildWebProxyLink(port, secretHex)
        Utils.setClipboard(this, webUri)
        toastSuccess(R.string.detour_tgproxy_copied)
    }

    private fun rotateSecret() {
        val wasRunning = TgWsProxyServer.isRunning()
        secretHex = TgWsProxyServer.regenerateSecretHex()
        if (wasRunning) {
            TgWsProxyService.stop(this)
            TgWsProxyService.start(this)
        }
        toastSuccess(R.string.detour_tgproxy_secret_rotated)
    }

    @Composable
    override fun ScreenContent() {
        val stats by TgWsProxyServer.stats.collectAsStateWithLifecycle()
        val colors = LocalDetourColors.current
        val scroll = rememberScrollState()
        val effectivePort = portInput.trim().toIntOrNull()?.takeIf { it in 1024..65535 } ?: stats.port

        Scaffold(
            contentWindowInsets = WindowInsets(0),
            topBar = {
                AppTopBar(
                    title = stringResource(R.string.detour_tgproxy_title),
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
                    .padding(horizontal = 16.dp, vertical = 12.dp),
                verticalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                Text(
                    text = stringResource(R.string.detour_tgproxy_subtitle),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )

                // Status card
                val cardShape = RoundedCornerShape(6.dp)
                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(cardShape)
                        .background(colors.panel)
                        .border(1.dp, if (stats.running) colors.accent else colors.line, cardShape)
                        .padding(14.dp),
                    verticalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        Box(
                            modifier = Modifier
                                .size(9.dp)
                                .clip(CircleShape)
                                .background(if (stats.running) colors.accent else colors.textSecondary),
                        )
                        Text(
                            text = stringResource(
                                if (stats.running) R.string.detour_tgproxy_status_on
                                else R.string.detour_tgproxy_status_off
                            ),
                            style = MaterialTheme.typography.titleSmall,
                            fontWeight = FontWeight.SemiBold,
                            color = colors.textPrimary,
                        )
                    }
                    Text(
                        text = "127.0.0.1:${stats.port}  ·  ${stringResource(R.string.detour_tgproxy_conns, stats.activeConnections, stats.totalConnections)}",
                        fontFamily = FontFamily.Monospace,
                        fontSize = 12.sp,
                        color = colors.textSecondary,
                    )
                    if (stats.bytesDown > 0L || stats.bytesUp > 0L || stats.lastRoute.isNotEmpty()) {
                        val routePart = if (stats.lastRoute.isNotEmpty()) "  ·  ${stats.lastRoute}" else ""
                        Text(
                            text = "↓ ${stats.bytesDown.toTrafficString()}  ↑ ${stats.bytesUp.toTrafficString()}$routePart",
                            fontFamily = FontFamily.Monospace,
                            fontSize = 11.sp,
                            color = colors.accent,
                        )
                    }
                    stats.lastError?.let { err ->
                        Text(
                            text = err,
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.error,
                        )
                    }
                }

                // Start / Stop + Open in Telegram buttons
                Button(
                    onClick = { toggleProxy(stats.running) },
                    modifier = Modifier.fillMaxWidth(),
                ) {
                    Text(
                        stringResource(
                            if (stats.running) R.string.detour_tgproxy_stop
                            else R.string.detour_tgproxy_start
                        )
                    )
                }

                OutlinedButton(
                    onClick = { openInTelegram(effectivePort) },
                    modifier = Modifier.fillMaxWidth(),
                ) {
                    Text(stringResource(R.string.detour_tgproxy_open_tg))
                }

                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    OutlinedButton(
                        onClick = { copyLink(effectivePort) },
                        modifier = Modifier.weight(1f),
                    ) {
                        Text(stringResource(R.string.detour_tgproxy_copy_link))
                    }
                    OutlinedButton(
                        onClick = { rotateSecret() },
                        modifier = Modifier.weight(1f),
                    ) {
                        Text(stringResource(R.string.detour_tgproxy_new_secret))
                    }
                }

                AppDivider()

                // Fronting toggle
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            text = stringResource(R.string.detour_tgproxy_fronting_title),
                            style = MaterialTheme.typography.titleSmall,
                        )
                        Text(
                            text = stringResource(R.string.detour_tgproxy_fronting_summary, TgWsProxyCrypto.FRONTING_SNI),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                    Switch(
                        checked = frontingEnabled,
                        onCheckedChange = {
                            frontingEnabled = it
                            TgWsProxyServer.setFrontingEnabled(it)
                        },
                    )
                }

                // Port input
                OutlinedTextField(
                    value = portInput,
                    onValueChange = { v ->
                        val digits = v.filter { it.isDigit() }.take(5)
                        portInput = digits
                        digits.toIntOrNull()?.takeIf { it in 1024..65535 }?.let { TgWsProxyServer.setPort(it) }
                    },
                    label = { Text(stringResource(R.string.detour_tgproxy_port_label)) },
                    singleLine = true,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                    modifier = Modifier.fillMaxWidth(),
                )

                // Optional custom Cloudflare Worker domain
                OutlinedTextField(
                    value = workerDomain,
                    onValueChange = {
                        workerDomain = it
                        TgWsProxyServer.setCustomWorkerDomain(it)
                    },
                    label = { Text(stringResource(R.string.detour_tgproxy_worker_label)) },
                    placeholder = { Text("my-tg-proxy.workers.dev") },
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth(),
                )

                Spacer(Modifier.height(4.dp))
                NavigationBarsSpacer()
            }
        }
    }
}