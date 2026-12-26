package com.winkvpn.android

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class OrbitalPhysicsTest {

    @Test
    fun phaseAdvancesContinuouslyWithoutJumpOnModeChange() {
        val physics = OrbitalPhysics()
        repeat(60) { physics.step(1f / 60f) }
        val before = physics.phaseRad

        // Switch from IDLE -> ACTIVE; next single frame must advance smoothly (no angle doubling jump!)
        physics.setMode(OrbitalMode.ACTIVE)
        physics.step(1f / 60f)
        val delta = physics.phaseRad - before
        assertTrue("Expected small continuous delta, got $delta", delta in 0.005..0.04)

        // Over 1 second of ACTIVE stepping, angular speed smoothly ramps toward ACTIVE target
        repeat(90) { physics.step(1f / 60f) }
        assertTrue(
            "Expected omega near ACTIVE target, got ${physics.currentOmega}",
            physics.currentOmega > 0.88f
        )
        assertTrue("Expected activeBlend near 1, got ${physics.activeBlend}", physics.activeBlend > 0.9f)
    }

    @Test
    fun connectingAndDegradedStatesBlendProperly() {
        val physics = OrbitalPhysics()
        physics.setMode(OrbitalMode.CONNECTING)
        repeat(60) { physics.step(1f / 60f) }
        assertTrue(physics.connectBlend > 0.9f)
        assertTrue(physics.currentOmega > 2.0f)

        physics.setMode(OrbitalMode.DEGRADED)
        physics.setTelemetry(throughput = 0.5f, isLocked = true)
        repeat(90) { physics.step(1f / 60f) }
        assertTrue(physics.degradedBlend > 0.9f)
        assertTrue(physics.activeBlend > 0.9f)
        assertTrue(physics.lockBlend > 0.9f)
    }

    @Test
    fun pressSpringCompressesAndReboundsCleanly() {
        val physics = OrbitalPhysics()
        physics.setPressed(true)
        repeat(20) { physics.step(1f / 60f) }
        assertTrue("Core should scale down when pressed: ${physics.coreScale}", physics.coreScale < 0.96f)

        physics.setPressed(false)
        repeat(60) { physics.step(1f / 60f) }
        assertEquals(1.0f, physics.coreScale, 0.005f)
    }

    @Test
    fun throughputNormalizationAndElapsedFormattingAreAccurate() {
        assertEquals(0f, OrbitalPhysics.normalizeThroughput(0L), 0.0001f)
        val mid = OrbitalPhysics.normalizeThroughput(256L * 1024L)
        assertTrue("256 KB/s should normalize to mid range, got $mid", mid in 0.5f..0.85f)
        assertEquals(1f, OrbitalPhysics.normalizeThroughput(10L * 1024L * 1024L), 0.0001f)

        assertEquals("00:00:00", OrbitalPhysics.formatElapsedSeconds(0L))
        assertEquals("00:00:00", OrbitalPhysics.formatElapsedSeconds(-5L))
        assertEquals("00:01:05", OrbitalPhysics.formatElapsedSeconds(65L))
        assertEquals("02:03:04", OrbitalPhysics.formatElapsedSeconds(7384L))
    }

    @Test
    fun reducedMotionSnapsImmediatelyWithoutSurge() {
        val physics = OrbitalPhysics()
        physics.setMode(OrbitalMode.ACTIVE)
        physics.triggerSurge()
        physics.step(1f / 60f, reducedMotion = true)
        assertEquals(1f, physics.activeBlend, 0.0001f)
        assertEquals(1f, physics.surgeProgress, 0.0001f)
        assertFalse(physics.surgeProgress < 1f)
    }
}
