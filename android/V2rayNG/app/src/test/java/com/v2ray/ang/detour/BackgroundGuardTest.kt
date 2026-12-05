package com.v2ray.ang.detour

import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Test

class BackgroundGuardTest {

    @Test
    fun `detectOem classifies Xiaomi Redmi POCO HyperOS devices`() {
        assertEquals(BackgroundGuard.OemFamily.XIAOMI, BackgroundGuard.detectOem("Xiaomi", "Redmi"))
        assertEquals(BackgroundGuard.OemFamily.XIAOMI, BackgroundGuard.detectOem("Xiaomi", "POCO"))
    }

    @Test
    fun `detectOem classifies Samsung Huawei and BBK devices`() {
        assertEquals(BackgroundGuard.OemFamily.SAMSUNG, BackgroundGuard.detectOem("samsung", "samsung"))
        assertEquals(BackgroundGuard.OemFamily.HUAWEI_HONOR, BackgroundGuard.detectOem("HONOR", "HONOR"))
        assertEquals(BackgroundGuard.OemFamily.BBK_COLOROS, BackgroundGuard.detectOem("OnePlus", "OnePlus"))
        assertEquals(BackgroundGuard.OemFamily.BBK_COLOROS, BackgroundGuard.detectOem("realme", "realme"))
    }

    @Test
    fun `detectOem returns STANDARD for Pixel and generic devices`() {
        assertEquals(BackgroundGuard.OemFamily.STANDARD, BackgroundGuard.detectOem("Google", "google"))
        assertEquals(BackgroundGuard.OemFamily.STANDARD, BackgroundGuard.detectOem(null, null))
    }
}