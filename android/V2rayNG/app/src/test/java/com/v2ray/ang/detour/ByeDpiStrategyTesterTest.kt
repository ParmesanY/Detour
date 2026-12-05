package com.v2ray.ang.detour

import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test

class ByeDpiStrategyTesterTest {

    @Test
    fun `substitutes white-list SNI placeholder and deduplicates lines`() {
        val raw = """
            # comment
            -n {sni} -Qr -f-1 -a1
            -n {sni} -Qr -f-1 -a1
            -d1 -s3+s -a1
        """.trimIndent()
        val parsed = ByeDpiStrategyTester.parseStrategyLines(raw, "max.ru")
        assertEquals(2, parsed.size)
        assertEquals("-n max.ru -Qr -f-1 -a1", parsed[0])
        assertEquals("-d1 -s3+s -a1", parsed[1])
    }

    @Test
    fun `ranks strategies by pass count descending then average latency ascending`() {
        val ranked = ByeDpiStrategyTester.rankResults(
            listOf(
                ByeDpiStrategyTester.StrategyScore("dead", passed = 0, total = 5, avgLatencyMs = -1),
                ByeDpiStrategyTester.StrategyScore("slow-full", passed = 5, total = 5, avgLatencyMs = 420),
                ByeDpiStrategyTester.StrategyScore("partial", passed = 3, total = 5, avgLatencyMs = 80),
                ByeDpiStrategyTester.StrategyScore("fast-full", passed = 5, total = 5, avgLatencyMs = 150),
            )
        )
        assertEquals(3, ranked.size)
        assertEquals("fast-full", ranked[0].args)
        assertEquals(100, ranked[0].percent)
        assertEquals("slow-full", ranked[1].args)
        assertEquals("partial", ranked[2].args)
        assertTrue(ranked.none { it.args == "dead" })
    }
}