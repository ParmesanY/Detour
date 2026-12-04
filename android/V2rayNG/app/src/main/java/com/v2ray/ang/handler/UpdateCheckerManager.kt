package com.v2ray.ang.handler

import android.os.Build
import com.v2ray.ang.AppConfig
import com.v2ray.ang.BuildConfig
import com.v2ray.ang.dto.CheckUpdateResult
import com.v2ray.ang.dto.GitHubRelease
import com.v2ray.ang.dto.UrlContentRequest
import com.v2ray.ang.util.HttpUtil
import com.v2ray.ang.util.JsonUtil
import com.v2ray.ang.util.LogUtil
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

object UpdateCheckerManager {

    private val NON_STABLE_MARKER = Regex("(?i)(nightly|alpha|beta|rc\\d*|dev|snapshot)")

    suspend fun checkForUpdate(includePreRelease: Boolean = false): CheckUpdateResult = withContext(Dispatchers.IO) {
        val url = AppConfig.APP_API_URL

        var response = HttpUtil.getUrlContent(
            UrlContentRequest(
                url = url,
                timeout = 5000
            )
        )
        if (response.isNullOrEmpty() && SettingsManager.isLocalProxyActive()) {
            val httpPort = SettingsManager.getHttpPort()
            if (httpPort > 0) {
                response = HttpUtil.getUrlContent(
                    UrlContentRequest(
                        url = url,
                        timeout = 5000,
                        httpPort = httpPort,
                        proxyUsername = SettingsManager.getSocksUsername(),
                        proxyPassword = SettingsManager.getSocksPassword()
                    )
                )
            }
        }
        if (response.isNullOrEmpty()) {
            throw IllegalStateException("Failed to get response")
        }

        val releases = JsonUtil.fromJsonSafe(response, Array<GitHubRelease>::class.java)?.toList()
            ?: emptyList()
        val isFdroid = BuildConfig.APPLICATION_ID.contains("fdroid", ignoreCase = true)
        val primaryAbi = Build.SUPPORTED_ABIS.firstOrNull().orEmpty()

        val result = selectBestUpdate(
            releases = releases,
            currentVersion = BuildConfig.VERSION_NAME,
            primaryAbi = primaryAbi,
            isFdroid = isFdroid,
            includePreRelease = includePreRelease
        )
        if (result.hasUpdate) {
            LogUtil.i(
                AppConfig.TAG,
                "Found new version: ${result.latestVersion} (current: ${BuildConfig.VERSION_NAME})"
            )
        }
        return@withContext result
    }

    /**
     * Picks the newest release in a unified desktop+Android repository that actually ships
     * a compatible APK for this device.
     *
     * Supports both unified tags (`v0.6.1`) and Android-scoped tags (`android-v0.6.1`).
     * In a unified repo, `android-v*` releases are flagged as GitHub prereleases so they do not
     * displace Desktop `/releases/latest`; therefore `android-vX.Y.Z` without a beta/rc/nightly
     * suffix is treated as a regular Android release.
     */
    internal fun selectBestUpdate(
        releases: List<GitHubRelease>,
        currentVersion: String,
        primaryAbi: String,
        isFdroid: Boolean,
        includePreRelease: Boolean
    ): CheckUpdateResult {
        var bestRelease: GitHubRelease? = null
        var bestVersion: String? = null
        var bestDownloadUrl: String? = null

        for (release in releases) {
            val parsed = parseAndroidVersion(release.tagName) ?: continue
            val isAndroidOnlyTag = release.tagName.startsWith("android-", ignoreCase = true)
            val isUnstable = NON_STABLE_MARKER.containsMatchIn(release.tagName) ||
                (!isAndroidOnlyTag && release.prerelease)
            if (isUnstable && !includePreRelease) continue

            if (compareVersions(parsed, currentVersion) <= 0) continue
            val apkUrl = findCompatibleApkUrl(release, primaryAbi, isFdroid) ?: continue

            if (bestVersion == null || compareVersions(parsed, bestVersion) > 0) {
                bestRelease = release
                bestVersion = parsed
                bestDownloadUrl = apkUrl
            }
        }

        val chosen = bestRelease ?: return CheckUpdateResult(hasUpdate = false)
        return CheckUpdateResult(
            hasUpdate = true,
            latestVersion = bestVersion.orEmpty(),
            releaseNotes = chosen.body,
            downloadUrl = bestDownloadUrl.orEmpty(),
            isPreRelease = chosen.prerelease
        )
    }

    /**
     * Extracts a clean dot-numeric version from tags like `v0.6.1`, `android-v0.6.1`,
     * or `android-v0.6.1-beta1`. Returns null for non-version tags such as `android-nightly`.
     */
    internal fun parseAndroidVersion(tagName: String): String? {
        var cleaned = tagName.trim()
        if (cleaned.startsWith("android-", ignoreCase = true)) {
            cleaned = cleaned.substring("android-".length)
        }
        if (cleaned.startsWith("v", ignoreCase = true)) {
            cleaned = cleaned.substring(1)
        }
        val core = cleaned.substringBefore('-').substringBefore('+')
        if (core.isEmpty()) return null
        val parts = core.split(".")
        if (parts.size !in 1..4) return null
        if (parts.any { it.toIntOrNull() == null }) return null
        return parts.joinToString(".")
    }

    internal fun compareVersions(version1: String, version2: String): Int {
        val v1 = parseAndroidVersion(version1)?.split(".")?.mapNotNull { it.toIntOrNull() } ?: return -1
        val v2 = parseAndroidVersion(version2)?.split(".")?.mapNotNull { it.toIntOrNull() } ?: return 1

        for (i in 0 until maxOf(v1.size, v2.size)) {
            val num1 = v1.getOrElse(i) { 0 }
            val num2 = v2.getOrElse(i) { 0 }
            if (num1 != num2) return num1 - num2
        }
        return 0
    }

    internal fun findCompatibleApkUrl(release: GitHubRelease, abi: String, isFdroid: Boolean): String? {
        val apks = release.assets.filter { it.name.endsWith(".apk", ignoreCase = true) }
        if (apks.isEmpty()) return null

        val flavorFiltered = if (isFdroid) {
            apks.filter { it.name.contains("fdroid", ignoreCase = true) }
        } else {
            apks.filter { !it.name.contains("fdroid", ignoreCase = true) }
        }
        if (flavorFiltered.isEmpty()) return null

        val exactAbi = if (abi.isNotBlank()) {
            flavorFiltered.firstOrNull { it.name.contains(abi, ignoreCase = true) }
        } else null
        if (exactAbi != null) return exactAbi.browserDownloadUrl

        return flavorFiltered.firstOrNull { it.name.contains("universal", ignoreCase = true) }
            ?.browserDownloadUrl
    }
}