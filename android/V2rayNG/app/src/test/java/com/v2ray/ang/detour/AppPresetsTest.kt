package com.v2ray.ang.detour

import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test

class AppPresetsTest {

    @Test
    fun allCategoriesHaveValidPackageNames() {
        val pkgRegex = Regex("^[a-zA-Z][a-zA-Z0-9_]*(\\.[a-zA-Z0-9_]+)+$")
        for (category in AppPresetCategory.entries) {
            val pkgs = AppPresets.packagesFor(category)
            assertTrue(pkgs.isNotEmpty(), "Category $category must not be empty")
            for (pkg in pkgs) {
                assertTrue(pkgRegex.matches(pkg), "Invalid package name $pkg in $category")
            }
        }
    }

    @Test
    fun sensitiveDefaultsCoverMajorRussianBanksAndGosuslugi() {
        assertTrue("ru.sberbankmobile" in AppPresets.SENSITIVE_DEFAULT_PACKAGES)
        assertTrue("com.idamob.tinkoff.android" in AppPresets.SENSITIVE_DEFAULT_PACKAGES)
        assertTrue("ru.vtb24.mobilebanking.android" in AppPresets.SENSITIVE_DEFAULT_PACKAGES)
        assertTrue("ru.alfabank.mobile.android" in AppPresets.SENSITIVE_DEFAULT_PACKAGES)
        assertTrue("ru.rostel" in AppPresets.SENSITIVE_DEFAULT_PACKAGES)
    }

    @Test
    fun toggleCategoryAddsAndRemovesOnlyInstalledPackagesOfThatCategory() {
        val installed = setOf(
            "ru.sberbankmobile",
            "com.idamob.tinkoff.android",
            "ru.rostel",
            "com.discord",
        )
        val initial = setOf("ru.sberbankmobile", "com.discord")

        // Partial selection -> adds remaining installed banks, keeps non-bank selection intact.
        val afterAdd = AppPresets.toggleCategory(initial, AppPresetCategory.BANKS, installed)
        assertEquals(setOf("ru.sberbankmobile", "com.idamob.tinkoff.android", "com.discord"), afterAdd)
        assertTrue(AppPresets.isCategoryFullySelected(afterAdd, AppPresetCategory.BANKS, installed))

        // Full selection -> removes installed banks, keeps non-bank selection intact.
        val afterRemove = AppPresets.toggleCategory(afterAdd, AppPresetCategory.BANKS, installed)
        assertEquals(setOf("com.discord"), afterRemove)
        assertFalse(AppPresets.isCategoryFullySelected(afterRemove, AppPresetCategory.BANKS, installed))
    }

    @Test
    fun toggleCategoryIsNoOpWhenNoneInstalled() {
        val installed = setOf("com.example.other")
        val initial = setOf("com.example.other")
        assertFalse(AppPresets.isCategoryFullySelected(initial, AppPresetCategory.BANKS, installed))
        assertEquals(initial, AppPresets.toggleCategory(initial, AppPresetCategory.BANKS, installed))
    }
}