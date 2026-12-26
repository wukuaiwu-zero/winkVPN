package com.winkvpn.android

import dev.liquidglass.core.GlassMath
import dev.liquidglass.core.GlassSprings
import dev.liquidglass.core.SpringParams
import dev.liquidglass.core.SpringState
import kotlin.math.PI
import kotlin.math.exp
import kotlin.math.log10

internal enum class OrbitalMode {
    IDLE,
    CONNECTING,
    ACTIVE,
    DEGRADED
}

/**
 * Pure-Kotlin animation physics & telemetry state machine for [QuantumOrbitalView].
 *
 * Keeps angular phase continuously integrated (zero instant angle jumps on state changes),
 * uses analytic damped springs from [dev.liquidglass.core] for tactile press & angular velocity,
 * and computes normalized telemetry metrics independently of Android Canvas for unit testing.
 */
internal class OrbitalPhysics {

    companion object {
        private const val TWO_PI = (PI * 2.0)
        private val SPEED_SPRING = SpringParams(omega = 6.2f, zeta = 0.94f)
        private val SURGE_DURATION_SEC = 0.68f

        fun targetOmega(mode: OrbitalMode, throughputNorm: Float): Float {
            val tp = throughputNorm.coerceIn(0f, 1f)
            return when (mode) {
                OrbitalMode.IDLE -> 0.46f
                OrbitalMode.CONNECTING -> 2.45f
                OrbitalMode.ACTIVE -> 0.96f + 0.72f * tp
                OrbitalMode.DEGRADED -> 0.72f
            }
        }

        fun normalizeThroughput(totalBytesPerSec: Long): Float {
            if (totalBytesPerSec <= 0L) return 0f
            val kbps = totalBytesPerSec / 1024.0
            // 0 KB/s -> 0, ~4 MB/s (4096 KB/s) -> 1.0 smoothly on log scale
            return (log10(kbps + 1.0) / log10(4096.0)).toFloat().coerceIn(0f, 1f)
        }

        fun formatElapsedSeconds(totalSeconds: Long): String {
            val sec = totalSeconds.coerceAtLeast(0L)
            val h = sec / 3600L
            val m = (sec % 3600L) / 60L
            val s = sec % 60L
            return String.format("%02d:%02d:%02d", h, m, s)
        }
    }

    var mode: OrbitalMode = OrbitalMode.IDLE
        private set

    var throughputNorm: Float = 0f
        private set

    var locked: Boolean = false
        private set

    /** Continuous orbital angle in radians — never jumps when speed changes. */
    var phaseRad: Double = 0.0
        private set

    /** Dedicated scanner sweep angle in radians for CONNECTING mode. */
    var scanRad: Double = 0.0
        private set

    private val omegaSpring = SpringState(x = targetOmega(OrbitalMode.IDLE, 0f))
    private val pressSpring = SpringState(x = 0f)
    private var pressTarget = 0f

    var activeBlend: Float = 0f
        private set
    var connectBlend: Float = 0f
        private set
    var degradedBlend: Float = 0f
        private set
    var lockBlend: Float = 0f
        private set
    var throughputBlend: Float = 0f
        private set

    /** 0f..1f expanding shockwave progress; 1f means inactive. */
    var surgeProgress: Float = 1f
        private set

    val currentOmega: Float get() = omegaSpring.x
    val pressValue: Float get() = pressSpring.x
    val coreScale: Float get() = (1f - 0.068f * pressSpring.x).coerceIn(0.88f, 1.06f)
    val ringScale: Float get() = (1f - 0.036f * pressSpring.x).coerceIn(0.92f, 1.04f)
    val isHighActivity: Boolean
        get() = mode != OrbitalMode.IDLE ||
            surgeProgress < 1f ||
            pressTarget > 0f ||
            !pressSpring.isSettled(pressTarget) ||
            activeBlend > 0.02f ||
            connectBlend > 0.02f ||
            degradedBlend > 0.02f

    fun setMode(newMode: OrbitalMode) {
        mode = newMode
    }

    fun setTelemetry(throughput: Float, isLocked: Boolean) {
        throughputNorm = throughput.coerceIn(0f, 1f)
        locked = isLocked
    }

    fun setPressed(pressed: Boolean) {
        pressTarget = if (pressed) 1f else 0f
    }

    fun triggerSurge() {
        surgeProgress = 0f
    }

    fun resetTransient() {
        pressTarget = 0f
        pressSpring.snap(0f)
        surgeProgress = 1f
    }

    /**
     * Advances simulation by [dtSeconds] (clamped safely to avoid frame-drop jumps).
     */
    fun step(dtSeconds: Float, reducedMotion: Boolean = false) {
        val dt = dtSeconds.coerceIn(0f, 0.05f)
        if (dt <= 0f) return

        val omegaTarget = targetOmega(mode, throughputNorm)
        if (reducedMotion) {
            omegaSpring.snap(omegaTarget)
            pressSpring.snap(pressTarget)
            activeBlend = if (mode == OrbitalMode.ACTIVE || mode == OrbitalMode.DEGRADED) 1f else 0f
            connectBlend = if (mode == OrbitalMode.CONNECTING) 1f else 0f
            degradedBlend = if (mode == OrbitalMode.DEGRADED) 1f else 0f
            lockBlend = if (locked && mode != OrbitalMode.IDLE) 1f else 0f
            throughputBlend = if (mode == OrbitalMode.ACTIVE) throughputNorm else 0f
            surgeProgress = 1f
            return
        }

        omegaSpring.step(omegaTarget, SPEED_SPRING, dt, reducedMotion = false)
        pressSpring.step(pressTarget, GlassSprings.PRESS, dt, reducedMotion = false)

        // Integrate continuous phase using smoothed angular speed
        phaseRad = (phaseRad + omegaSpring.x.toDouble() * dt.toDouble()) % (TWO_PI * 120.0)
        scanRad = (scanRad + (3.6 + 1.4 * connectBlend) * dt.toDouble()) % TWO_PI

        // Smooth visual blend channels
        val fastAlpha = 1f - exp((-7.5f * dt).toDouble()).toFloat()
        val medAlpha = 1f - exp((-4.8f * dt).toDouble()).toFloat()

        val activeTarget = if (mode == OrbitalMode.ACTIVE || mode == OrbitalMode.DEGRADED) 1f else 0f
        val connectTarget = if (mode == OrbitalMode.CONNECTING) 1f else 0f
        val degradedTarget = if (mode == OrbitalMode.DEGRADED) 1f else 0f
        val lockTarget = if (locked && mode != OrbitalMode.IDLE) 1f else 0f
        val tpTarget = if (mode == OrbitalMode.ACTIVE) throughputNorm else 0f

        activeBlend = GlassMath.lerp(activeBlend, activeTarget, fastAlpha)
        connectBlend = GlassMath.lerp(connectBlend, connectTarget, fastAlpha)
        degradedBlend = GlassMath.lerp(degradedBlend, degradedTarget, fastAlpha)
        lockBlend = GlassMath.lerp(lockBlend, lockTarget, medAlpha)
        throughputBlend = GlassMath.lerp(throughputBlend, tpTarget, medAlpha)

        if (surgeProgress < 1f) {
            surgeProgress = (surgeProgress + dt / SURGE_DURATION_SEC).coerceAtMost(1f)
        }
    }
}
