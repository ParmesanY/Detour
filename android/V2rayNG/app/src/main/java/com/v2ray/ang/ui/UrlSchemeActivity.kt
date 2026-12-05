package com.v2ray.ang.ui

import android.content.Intent
import android.net.Uri
import android.os.Bundle
import androidx.compose.runtime.Composable
import com.v2ray.ang.AppConfig
import com.v2ray.ang.R
import com.v2ray.ang.detour.ProviderLinks
import com.v2ray.ang.extension.toastError
import com.v2ray.ang.ui.base.BaseComponentActivity
import com.v2ray.ang.ui.main.MainActivity
import com.v2ray.ang.util.LogUtil
import java.net.URLDecoder

class UrlSchemeActivity : BaseComponentActivity() {

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        var payload: String? = null
        try {
            when (intent?.action) {
                Intent.ACTION_SEND -> {
                    if ("text/plain" == intent.type) {
                        payload = intent.getStringExtra(Intent.EXTRA_TEXT)
                            ?.let { ProviderLinks.normalizeImportText(it) }
                    }
                }

                Intent.ACTION_VIEW -> {
                    val uri: Uri? = intent.data
                    val raw = intent.dataString
                    val extracted = ProviderLinks.extractImportPayload(raw)
                    if (!extracted.isNullOrBlank()) {
                        payload = extracted
                    } else if (uri?.host == "install-config" || uri?.host == "install-sub") {
                        val shareUrl = uri.getQueryParameter("url").orEmpty()
                        if (shareUrl.isNotBlank()) {
                            var decoded = try {
                                URLDecoder.decode(shareUrl, "UTF-8")
                            } catch (_: Exception) {
                                shareUrl
                            }
                            val parsed = Uri.parse(decoded)
                            if (parsed?.fragment.isNullOrEmpty() && !uri.fragment.isNullOrEmpty()) {
                                decoded += "#${uri.fragment}"
                            }
                            payload = decoded
                        }
                    } else {
                        toastError(R.string.toast_failure)
                    }
                }
            }

            val mainIntent = Intent(this, MainActivity::class.java).apply {
                if (!payload.isNullOrBlank()) {
                    putExtra(MainActivity.EXTRA_IMPORT_PAYLOAD, payload)
                }
            }
            startActivity(mainIntent)
            finish()
        } catch (e: Exception) {
            LogUtil.e(AppConfig.TAG, "Error processing URL scheme", e)
            finish()
        }
    }

    @Composable
    override fun ScreenContent() {
    }
}