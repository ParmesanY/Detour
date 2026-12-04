package com.v2ray.ang.handler

import com.v2ray.ang.dto.GitHubRelease
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test

class UpdateCheckerManagerTest {

    @Test
    fun parseAndroidVersionHandlesUnifiedAndScopedTagsSafely() {
        assertEquals("0.6.1", UpdateCheckerManager.parseAndroidVersion("v0.6.1"))
        assertEquals("0.6.1", UpdateCheckerManager.parseAndroidVersion("android-v0.6.1"))
        assertEquals("0.6.2", UpdateCheckerManager.parseAndroidVersion("android-v0.6.2-beta1"))
        assertEquals("1.0.0", UpdateCheckerManager.parseAndroidVersion("1.0.0"))
        assertNull(UpdateCheckerManager.parseAndroidVersion("android-nightly"))
        assertNull(UpdateCheckerManager.parseAndroidVersion("nightly"))
        assertNull(UpdateCheckerManager.parseAndroidVersion(""))
    }

    @Test
    fun selectBestUpdateIgnoresDesktopOnlyReleasesAndNightly() {
        val releases = listOf(
            GitHubRelease(
                tagName = "v0.9.0",
                body = "Desktop only",
                assets = listOf(
                    GitHubRelease.Asset("Detour-v0.9.0-win-x64.zip", "https://example.com/win.zip"),
                    GitHubRelease.Asset("Detour-v0.9.0-linux-x64.tar.gz", "https://example.com/linux.tar.gz"),
                ),
                prerelease = false,
            ),
            GitHubRelease(
                tagName = "android-nightly",
                body = "Nightly build",
                assets = listOf(
                    GitHubRelease.Asset("Detour-v0.6.2-arm64-v8a-debug.apk", "https://example.com/nightly.apk"),
                ),
                prerelease = true,
            ),
            GitHubRelease(
                tagName = "android-v0.6.2",
                body = "Android 0.6.2",
                assets = listOf(
                    GitHubRelease.Asset("Detour-v0.6.2-arm64-v8a.apk", "https://example.com/arm64.apk"),
                    GitHubRelease.Asset("Detour-v0.6.2-universal.apk", "https://example.com/universal.apk"),
                ),
                prerelease = true,
            ),
        )

        val result = UpdateCheckerManager.selectBestUpdate(
            releases = releases,
            currentVersion = "0.6.1",
            primaryAbi = "arm64-v8a",
            isFdroid = false,
            includePreRelease = false,
        )
        assertTrue(result.hasUpdate)
        assertEquals("0.6.2", result.latestVersion)
        assertEquals("https://example.com/arm64.apk", result.downloadUrl)
    }

    @Test
    fun selectBestUpdateFallsBackToUniversalApkWhenExactAbiMissing() {
        val releases = listOf(
            GitHubRelease(
                tagName = "v0.6.3",
                body = "Unified release",
                assets = listOf(
                    GitHubRelease.Asset("Detour-v0.6.3-win-x64.zip", "https://example.com/win.zip"),
                    GitHubRelease.Asset("Detour-v0.6.3-universal.apk", "https://example.com/universal.apk"),
                ),
                prerelease = false,
            ),
        )

        val result = UpdateCheckerManager.selectBestUpdate(
            releases = releases,
            currentVersion = "0.6.1",
            primaryAbi = "x86_64",
            isFdroid = false,
            includePreRelease = false,
        )
        assertTrue(result.hasUpdate)
        assertEquals("0.6.3", result.latestVersion)
        assertEquals("https://example.com/universal.apk", result.downloadUrl)
    }

    @Test
    fun selectBestUpdateReturnsFalseWhenAlreadyUpToDate() {
        val releases = listOf(
            GitHubRelease(
                tagName = "android-v0.6.1",
                body = "Current",
                assets = listOf(
                    GitHubRelease.Asset("Detour-v0.6.1-arm64-v8a.apk", "https://example.com/arm64.apk"),
                ),
                prerelease = true,
            ),
        )

        val result = UpdateCheckerManager.selectBestUpdate(
            releases = releases,
            currentVersion = "0.6.1",
            primaryAbi = "arm64-v8a",
            isFdroid = false,
            includePreRelease = false,
        )
        assertFalse(result.hasUpdate)
    }
}