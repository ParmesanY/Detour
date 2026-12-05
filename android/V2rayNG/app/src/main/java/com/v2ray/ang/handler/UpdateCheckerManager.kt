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
import java.net.HttpURLConnection
import java.net.URL

object UpdateCheckerManager {

    private val NON_STABLE_MARKER = Regex("(?i)(nightly|alpha|beta|rc\\d*|dev|snapshot)")
    private const val PREF_LAST_AUTO_CHECK_MS = "detour_last_update_check_ms"
    private const val PREF_DISMISSED_UPDATE_VER = "detour_dismissed_update_ver"
    private const val AUTO_CHECK_INTERVAL_MS = 12L * 60L * 60L * 1000L
    private const val API_COOLDOWN_DEFAULT_MS = 30L * 60L * 1000L

    @Volatile
    private var apiCooldownUntilMs: Long = 0L

    fun shouldRunAutoCheck(nowMs: Long = System.currentTimeMillis()): Boolean {
        val last = MmkvManager.decodeSettingsString(PREF_LAST_AUTO_CHECK_MS)?.toLongOrNull() ?: 0L
        return (nowMs - last) >= AUTO_CHECK_INTERVAL_MS
    }

    fun markAutoChecked(nowMs: Long = System.currentTimeMillis()) {
        MmkvManager.encodeSettings(PREF_LAST_AUTO_CHECK_MS, nowMs.toString())
    }

    fun dismissUpdateBanner(version: String) {
        MmkvManager.encodeSettings(PREF_DISMISSED_UPDATE_VER, version.trim())
    }

    fun isBannerDismissed(version: String): Boolean =
        MmkvManager.decodeSettingsString(PREF_DISMISSED_UPDATE_VER)?.trim() == version.trim()

    /**
     * Quiet background update check called on app start (at most once per 12h).
     * Never throws; returns a [CheckUpdateResult] only when a newer non-dismissed release exists.
     */
    suspend fun checkForUpdateQuietly(): CheckUpdateResult? = withContext(Dispatchers.IO) {
        val now = System.currentTimeMillis()
        if (!shouldRunAutoCheck(now)) return@withContext null
        markAutoChecked(now)
        val result = runCatching { checkForUpdate(includePreRelease = false) }.getOrNull() ?: return@withContext null
        val latest = result.latestVersion?.takeIf { it.isNotBlank() } ?: return@withContext null
        if (!result.hasUpdate || isBannerDismissed(latest)) {
            return@withContext null
        }
        result
    }

    suspend fun checkForUpdate(includePreRelease: Boolean = false): CheckUpdateResult = withContext(Dispatchers.IO) {
        val url = AppConfig.APP_API_URL
        val now = System.currentTimeMillis()

        var response: String? = null
        if (now >= apiCooldownUntilMs) {
            response = fetchApiWithRateLimitGuard(url)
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
        }

        if (!response.isNullOrEmpty()) {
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

        // Zero-rate-limit fallback: inspect GitHub web redirect on `/releases/latest`
        val redirectFallback = checkLatestViaWebRedirect(BuildConfig.VERSION_NAME)
        if (redirectFallback != null) {
            return@withContext redirectFallback
        }
        throw IllegalStateException("Failed to get response")
    }

    private fun fetchApiWithRateLimitGuard(url: String): String? {
        var conn: HttpURLConnection? = null
        return try {
            conn = (URL(url).openConnection() as HttpURLConnection).apply {
                requestMethod = "GET"
                connectTimeout = 5000
                readTimeout = 5000
                useCaches = false
                setRequestProperty("Accept", "application/vnd.github+json")
                setRequestProperty("User-Agent", "DetourAndroid/${BuildConfig.VERSION_NAME}")
            }
            val code = conn.responseCode
            if (code in 200..299) {
                apiCooldownUntilMs = 0L
                conn.inputStream?.bufferedReader()?.use { it.readText() }
            } else {
                if (code == 403 || code == 429) {
                    val now = System.currentTimeMillis()
                    val retryAfter = conn.getHeaderField("Retry-After")?.trim()?.toLongOrNull()
                        ?.takeIf { it > 0L }?.let { now + it * 1000L }
                    val rateReset = conn.getHeaderField("X-RateLimit-Reset")?.trim()?.toLongOrNull()
                        ?.takeIf { it > 0L }?.let { it * 1000L }
                    apiCooldownUntilMs = listOfNotNull(retryAfter, rateReset)
                        .filter { it > now }
                        .minOrNull()
                        ?: (now + API_COOLDOWN_DEFAULT_MS)
                }
                null
            }
        } catch (_: Exception) {
            null
        } finally {
            conn?.disconnect()
        }
    }

    internal fun extractTagFromRedirectLocation(location: String?): String? {
        val loc = location?.trim().orEmpty()
        val marker = "/releases/tag/"
        val idx = loc.indexOf(marker)
        if (idx < 0) return null
        return loc.substring(idx + marker.length)
            .substringBefore('?')
            .substringBefore('#')
            .substringBefore('/')
            .takeIf { it.isNotBlank() }
    }

    private fun checkLatestViaWebRedirect(currentVersion: String): CheckUpdateResult? {
        val webUrl = "${AppConfig.APP_URL}/releases/latest"
        var conn: HttpURLConnection? = null
        return try {
            conn = (URL(webUrl).openConnection() as HttpURLConnection).apply {
                requestMethod = "HEAD"
                instanceFollowRedirects = false
                connectTimeout = 5000
                readTimeout = 5000
                setRequestProperty("User-Agent", "DetourAndroid/$currentVersion")
            }
            val code = conn.responseCode
            if (code !in 300..399) return null
            val tag = extractTagFromRedirectLocation(conn.getHeaderField("Location")) ?: return null
            val parsed = parseAndroidVersion(tag) ?: return null
            if (compareVersions(parsed, currentVersion) > 0) {
                CheckUpdateResult(
                    hasUpdate = true,
                    latestVersion = parsed,
                    downloadUrl = "${AppConfig.APP_URL}/releases/tag/$tag",
                    isPreRelease = false,
                )
            } else {
                CheckUpdateResult(hasUpdate = false)
            }
        } catch (_: Exception) {
            null
        } finally {
            conn?.disconnect()
        }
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