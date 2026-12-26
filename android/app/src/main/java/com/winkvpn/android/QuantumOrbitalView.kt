package com.winkvpn.android

import android.animation.ValueAnimator
import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.LinearGradient
import android.graphics.Matrix
import android.graphics.Paint
import android.graphics.Path
import android.graphics.RadialGradient
import android.graphics.Rect
import android.graphics.RectF
import android.graphics.RuntimeShader
import android.graphics.Shader
import android.graphics.SweepGradient
import android.graphics.Typeface
import android.os.Build
import android.os.SystemClock
import android.text.TextPaint
import android.text.TextUtils
import android.view.Choreographer
import android.view.HapticFeedbackConstants
import android.view.MotionEvent
import android.view.View
import android.view.ViewConfiguration
import androidx.core.graphics.ColorUtils
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.cos
import kotlin.math.hypot
import kotlin.math.sin

internal class QuantumOrbitalView(context: Context) : View(context) {

    var onActionClick: (() -> Unit)? = null

    private val physics = OrbitalPhysics()

    private var stateLabel = "网关待机"
    private var metricLabel = "READY"
    private var subLabel = "-- ms · 未测"
    private var elapsedStartMs = 0L
    private var lastRenderedSecond = -1L

    private val density = context.resources.displayMetrics.density
    private val touchSlop = ViewConfiguration.get(context).scaledTouchSlop
    private var downX = 0f
    private var downY = 0f
    private var pointerActive = false

    // Choreographer-driven frame loop (zero per-frame allocations, auto-pauses off-screen)
    private var frameLoopRunning = false
    private var lastFrameNanos = 0L
    private var lastDrawUptimeMs = 0L
    private val visibleRect = Rect()
    private val frameCallback = object : Choreographer.FrameCallback {
        override fun doFrame(frameTimeNanos: Long) {
            if (!frameLoopRunning) return
            val reducedMotion = !ValueAnimator.areAnimatorsEnabled()
            val dtSec = if (lastFrameNanos == 0L) {
                1f / 60f
            } else {
                ((frameTimeNanos - lastFrameNanos) / 1_000_000_000.0).toFloat().coerceIn(0f, 0.05f)
            }
            lastFrameNanos = frameTimeNanos

            // Skip work while scrolled completely off-screen in a parent ScrollView
            val onScreen = isShown && width > 0 && height > 0 && getGlobalVisibleRect(visibleRect)
            if (!onScreen) {
                Choreographer.getInstance().postFrameCallbackDelayed(this, 120L)
                return
            }

            physics.step(dtSec, reducedMotion)

            // Smooth 1-second local elapsed clock when live-timing an active session
            val nowMs = System.currentTimeMillis()
            var secondTicked = false
            if (elapsedStartMs > 0L && (physics.mode == OrbitalMode.ACTIVE || physics.mode == OrbitalMode.DEGRADED)) {
                val sec = ((nowMs - elapsedStartMs) / 1000L).coerceAtLeast(0L)
                if (sec != lastRenderedSecond) {
                    lastRenderedSecond = sec
                    metricLabel = OrbitalPhysics.formatElapsedSeconds(sec)
                    secondTicked = true
                }
            }

            // Full native refresh (up to 120Hz+) during active/connecting/press/surge; gentle 60fps at idle
            val uptime = SystemClock.uptimeMillis()
            val minIntervalMs = if (physics.isHighActivity) 0L else 16L
            if (secondTicked || uptime - lastDrawUptimeMs >= minIntervalMs) {
                lastDrawUptimeMs = uptime
                invalidate()
            }

            if (!reducedMotion) {
                Choreographer.getInstance().postFrameCallback(this)
            } else {
                frameLoopRunning = false
            }
        }
    }

    // Cached theme colors (re-parsed ONLY on theme change — zero Color.parseColor in onDraw!)
    private var cachedTheme: AppTheme? = null
    private var cRingA = 0
    private var cRingB = 0
    private var cGold = 0
    private var cActive = 0
    private var cTrack = 0
    private var cCoreFill = 0
    private var cCabinBorder = 0
    private var cCabinText = 0
    private var cCabinMuted = 0
    private var cWarn = 0
    private var cBad = 0
    private var isLightCabin = false

    // Geometry & pre-computed starfield / dust buffers
    private val arcRect = RectF()
    private val starPath = Path()
    private val shaderMatrix = Matrix()
    private val starX = FloatArray(STAR_COUNT)
    private val starY = FloatArray(STAR_COUNT)
    private val starR = FloatArray(STAR_COUNT)
    private val starIsFourPt = BooleanArray(STAR_COUNT)
    private val starUseViolet = BooleanArray(STAR_COUNT)
    private var starCacheW = 0
    private var starCacheH = 0

    private val dustX = FloatArray(DUST_COUNT) { cos(it * 2.399963).toFloat() }
    private val dustY = FloatArray(DUST_COUNT) { sin(it * 2.399963).toFloat() }
    private val dustSpread = FloatArray(DUST_COUNT) { ((it * 139 % 311) / 311f - 0.5f) }
    private val dustBuf = FloatArray(DUST_COUNT * 2)

    // Reusable Paints
    private val trackPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeWidth = 1.15f * density
    }
    private val ringPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeCap = Paint.Cap.ROUND
    }
    private val trailPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeCap = Paint.Cap.ROUND
    }
    private val fillPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.FILL
    }
    private val glowPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.FILL
    }
    private val domePaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.FILL
    }
    private val specularPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.FILL
    }
    private val statePaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        textAlign = Paint.Align.CENTER
        typeface = Typeface.DEFAULT_BOLD
    }
    private val metricPaint = TextPaint(Paint.ANTI_ALIAS_FLAG).apply {
        textAlign = Paint.Align.CENTER
        typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
    }
    private val subPaint = TextPaint(Paint.ANTI_ALIAS_FLAG).apply {
        textAlign = Paint.Align.CENTER
        typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
    }

    // Reusable unit-radius radial aura scaled in canvas space
    private val auraPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        shader = RadialGradient(
            0f, 0f, 1f,
            intArrayOf(0xFF8EEFFF.toInt(), 0x995D8BFF.toInt(), 0x446F53F9, 0x006F53F9),
            null,
            Shader.TileMode.CLAMP
        )
    }
    private val warnAuraPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        shader = RadialGradient(
            0f, 0f, 1f,
            intArrayOf(0xFFFFD166.toInt(), 0x88FF7A59.toInt(), 0x33FF4D6A, 0x00FF4D6A),
            null,
            Shader.TileMode.CLAMP
        )
    }

    // Cached SweepGradients replacing ~200 segmented drawArc calls per frame
    private var cachedTrailKey = 0L
    private var iceTrailShader: SweepGradient? = null
    private var violetTrailShader: SweepGradient? = null
    private var cometTrailShader: SweepGradient? = null
    private var classicRingAShader: SweepGradient? = null
    private var classicRingBShader: SweepGradient? = null
    private var classicActiveShader: SweepGradient? = null
    private var scanArcShader: SweepGradient? = null

    // Cached dome gradients for non-AGSL core polish
    private var cachedDomeRadius = 0f
    private var cachedDomeColor = 0
    private var cachedDomeCx = 0f
    private var cachedDomeCy = 0f
    private var domeGrad: RadialGradient? = null
    private var topSpecularGrad: LinearGradient? = null

    // AGSL Liquid Glass optical sphere shader (API 33+, runs natively on OnePlus 15T!)
    private var glassOrbShader: Any? = null
    private val glassOrbPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.FILL }
    private var agslChecked = false

    // Ellipsized text caches
    private var cachedSubWidth = 0f
    private var cachedSubLabel = ""
    private var cachedSubText = ""
    private var cachedMetricWidth = 0f
    private var cachedMetricLabel = ""
    private var cachedMetricText = ""
    private var cachedMetricSize = 0f

    init {
        isClickable = true
        isFocusable = true
        setOnClickListener {
            performHapticFeedback(HapticFeedbackConstants.CONTEXT_CLICK)
            physics.triggerSurge()
            onActionClick?.invoke()
        }
    }

    fun setState(
        isActive: Boolean,
        title: String,
        metric: String,
        subtitle: String,
        mode: OrbitalMode = if (isActive) OrbitalMode.ACTIVE else OrbitalMode.IDLE,
        elapsedSinceMs: Long = 0L
    ) {
        val resolvedMode = if (mode == OrbitalMode.IDLE && isActive) OrbitalMode.ACTIVE else mode
        physics.setMode(resolvedMode)
        stateLabel = title
        subLabel = subtitle
        elapsedStartMs = if (resolvedMode == OrbitalMode.ACTIVE || resolvedMode == OrbitalMode.DEGRADED) {
            elapsedSinceMs
        } else {
            0L
        }
        if (elapsedStartMs > 0L) {
            val sec = ((System.currentTimeMillis() - elapsedStartMs) / 1000L).coerceAtLeast(0L)
            lastRenderedSecond = sec
            metricLabel = OrbitalPhysics.formatElapsedSeconds(sec)
        } else {
            lastRenderedSecond = -1L
            metricLabel = metric
        }
        contentDescription = "$title，$metricLabel，$subtitle"
        invalidate()
    }

    fun setTelemetry(throughputNorm: Float, locked: Boolean = false) {
        physics.setTelemetry(throughputNorm, locked)
    }

    fun triggerSurge() {
        physics.triggerSurge()
        invalidate()
    }

    override fun onTouchEvent(event: MotionEvent): Boolean {
        if (!isEnabled) return super.onTouchEvent(event)
        when (event.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                downX = event.x
                downY = event.y
                pointerActive = true
                physics.setPressed(true)
                invalidate()
                return true
            }
            MotionEvent.ACTION_MOVE -> {
                if (pointerActive) {
                    val inside = event.x >= -touchSlop && event.x <= width + touchSlop &&
                        event.y >= -touchSlop && event.y <= height + touchSlop
                    val movedTooFar = hypot(event.x - downX, event.y - downY) > width * 0.48f
                    val keepPressed = inside && !movedTooFar
                    physics.setPressed(keepPressed)
                    if (!keepPressed) pointerActive = false
                }
                return true
            }
            MotionEvent.ACTION_UP -> {
                val shouldClick = pointerActive
                pointerActive = false
                physics.setPressed(false)
                invalidate()
                if (shouldClick) {
                    performClick()
                }
                return true
            }
            MotionEvent.ACTION_CANCEL -> {
                pointerActive = false
                physics.setPressed(false)
                invalidate()
                return true
            }
        }
        return super.onTouchEvent(event)
    }

    override fun performClick(): Boolean {
        return super.performClick()
    }

    override fun onVisibilityAggregated(isVisible: Boolean) {
        super.onVisibilityAggregated(isVisible)
        if (isVisible) startFrameLoop() else stopFrameLoop()
    }

    override fun onDetachedFromWindow() {
        stopFrameLoop()
        physics.resetTransient()
        super.onDetachedFromWindow()
    }

    private fun startFrameLoop() {
        if (frameLoopRunning) return
        if (!ValueAnimator.areAnimatorsEnabled()) {
            invalidate()
            return
        }
        frameLoopRunning = true
        lastFrameNanos = 0L
        Choreographer.getInstance().postFrameCallback(frameCallback)
    }

    private fun stopFrameLoop() {
        if (!frameLoopRunning) return
        frameLoopRunning = false
        Choreographer.getInstance().removeFrameCallback(frameCallback)
    }

    private fun ensureThemeCache() {
        val theme = ThemeStore.currentTheme
        if (cachedTheme == theme) return
        cachedTheme = theme
        cRingA = Color.parseColor(P.ORB_RING_A)
        cRingB = Color.parseColor(P.ORB_RING_B)
        cGold = Color.parseColor(P.ORB_GOLD)
        cActive = Color.parseColor(P.ORB_ACTIVE)
        cTrack = Color.parseColor(P.ORB_TRACK)
        cCoreFill = Color.parseColor(P.ORB_CORE_FILL)
        cCabinBorder = Color.parseColor(P.CABIN_BORDER)
        cCabinText = Color.parseColor(P.CABIN_TEXT)
        cCabinMuted = Color.parseColor(P.CABIN_MUTED)
        cWarn = Color.parseColor(P.NAT_WARN)
        cBad = Color.parseColor(P.NAT_BAD)
        isLightCabin = !P.IS_CABIN_DARK
        cachedTrailKey = 0L
        cachedDomeColor = 0
    }

    private fun ensureStars(w: Int, h: Int) {
        if (starCacheW == w && starCacheH == h) return
        starCacheW = w
        starCacheH = h
        for (i in 0 until STAR_COUNT) {
            val k = i + 1
            starX[i] = w * ((k * 137 % 293) / 293f)
            starY[i] = h * ((k * 71 % 211) / 211f)
            starR[i] = density * (0.48f + (k % 4) * 0.20f)
            starIsFourPt[i] = (k % 8 == 0)
            starUseViolet[i] = (k % 3 == 0)
        }
    }

    private fun ensureTrailShaders(cx: Float, cy: Float, iceColor: Int, violetColor: Int, activeColor: Int) {
        val key = (cx.toInt().toLong() shl 48) xor
            (cy.toInt().toLong() shl 32) xor
            (iceColor.toLong() and 0xFFFFL) xor
            ((activeColor.toLong() and 0xFFFFL) shl 16)
        if (cachedTrailKey == key) return
        cachedTrailKey = key

        iceTrailShader = makeTrailSweep(cx, cy, iceColor, Color.WHITE, 0.26f)
        violetTrailShader = makeTrailSweep(cx, cy, violetColor, ColorUtils.blendARGB(violetColor, Color.WHITE, 0.72f), 0.28f)
        cometTrailShader = makeTrailSweep(cx, cy, violetColor, Color.WHITE, 0.34f)
        classicRingAShader = makeTrailSweep(cx, cy, cRingA, ColorUtils.blendARGB(cRingA, Color.WHITE, 0.45f), 0.32f)
        classicRingBShader = makeTrailSweep(cx, cy, cRingB, ColorUtils.blendARGB(cRingB, Color.WHITE, 0.45f), 0.30f)
        classicActiveShader = makeTrailSweep(cx, cy, activeColor, Color.WHITE, 0.36f)
        scanArcShader = makeTrailSweep(cx, cy, activeColor, Color.WHITE, 0.28f)
    }

    private fun makeTrailSweep(cx: Float, cy: Float, baseColor: Int, headColor: Int, arcFrac: Float): SweepGradient {
        val tailStart = (1f - arcFrac).coerceIn(0.45f, 0.90f)
        val mid = tailStart + arcFrac * 0.65f
        val head = 0.992f
        val colors = intArrayOf(
            Color.TRANSPARENT,
            Color.TRANSPARENT,
            ColorUtils.setAlphaComponent(baseColor, 48),
            ColorUtils.setAlphaComponent(baseColor, 205),
            headColor,
            Color.TRANSPARENT
        )
        val positions = floatArrayOf(0f, tailStart, tailStart + arcFrac * 0.22f, mid, head, 1f)
        return SweepGradient(cx, cy, colors, positions)
    }

    private fun ensureAgslOrbShader(): Any? {
        if (agslChecked) return glassOrbShader
        agslChecked = true
        if (Build.VERSION.SDK_INT >= 33) {
            glassOrbShader = runCatching { RuntimeShader(ORB_GLASS_AGSL) }.getOrNull()
        }
        return glassOrbShader
    }

    override fun onDraw(canvas: Canvas) {
        super.onDraw(canvas)
        val w = width
        val h = height
        val cx = w / 2f
        val cy = h / 2f
        val maxR = minOf(cx, cy) - 6f * density
        if (maxR <= 10f) return

        ensureThemeCache()
        val degradedT = physics.degradedBlend
        val activeT = physics.activeBlend
        val connectT = physics.connectBlend
        val lockT = physics.lockBlend

        // Accent smoothly shifts toward warm amber/coral when链路告警 (DEGRADED)
        val liveAccent = ColorUtils.blendARGB(cActive, cWarn, degradedT)

        if (ThemeStore.currentTheme == AppTheme.GLASS) {
            val ice = ColorUtils.blendARGB(
                ColorUtils.blendARGB(cRingA, cActive, activeT),
                cWarn,
                degradedT * 0.85f
            )
            val violet = ColorUtils.blendARGB(cRingB, cBad, degradedT * 0.55f)
            ensureStars(w, h)
            ensureTrailShaders(cx, cy, ice, violet, liveAccent)
            drawGalaxy(canvas, cx, cy, maxR, ice, violet, liveAccent, activeT, connectT, degradedT, lockT)
            return
        }

        ensureTrailShaders(cx, cy, cRingA, cRingB, liveAccent)
        drawClassicOrb(canvas, cx, cy, maxR, liveAccent, activeT, connectT, degradedT, lockT)
    }

    // -------------------------------------------------------------------------
    // Classic Themes (Quantum / Silver / Switch OLED / Kirby) — Enhanced Depth
    // -------------------------------------------------------------------------

    private fun drawClassicOrb(
        canvas: Canvas,
        cx: Float,
        cy: Float,
        maxR: Float,
        liveAccent: Int,
        activeT: Float,
        connectT: Float,
        degradedT: Float,
        lockT: Float
    ) {
        val isKirby = ThemeStore.currentTheme == AppTheme.KIRBY
        val phase = physics.phaseRad
        val spinDeg = Math.toDegrees(phase).toFloat()
        val pulse = (0.5f + 0.5f * sin(phase * 2.4).toFloat())

        val ringScale = physics.ringScale
        val coreScale = physics.coreScale

        // Ambient radial aura behind dial (breathes gently with state & throughput)
        val haloColor = ColorUtils.blendARGB(cRingA, liveAccent, maxOf(activeT, connectT * 0.7f))
        val haloAlpha = (24f + 34f * activeT + 22f * connectT + 14f * pulse * activeT + 16f * physics.pressValue)
            .toInt().coerceIn(0, 120)
        glowPaint.color = ColorUtils.setAlphaComponent(haloColor, haloAlpha)
        canvas.drawCircle(cx, cy, maxR * (0.94f + 0.04f * pulse * activeT) * ringScale, glowPaint)

        // Concentric guide tracks
        val rOuter = maxR * 0.91f * ringScale
        val rMid = maxR * 0.785f * ringScale
        val rInner = maxR * 0.675f * ringScale
        val rCore = maxR * 0.61f * coreScale

        trackPaint.color = cTrack
        canvas.drawCircle(cx, cy, rOuter, trackPaint)
        canvas.drawCircle(cx, cy, rMid, trackPaint)

        // Expanding energy surge ring on press/state change
        drawSurgeWave(canvas, cx, cy, rCore, maxR * 0.46f, liveAccent)

        // Outer ring — smooth SweepGradient energy tails (replaces flat static strokes)
        val outerAngle = spinDeg
        val midAngle = -spinDeg * 1.42f
        val innerAngle = spinDeg * 2.05f

        val outerShader = if (activeT > 0.35f) classicActiveShader else classicRingBShader
        val outerColor = ColorUtils.blendARGB(cRingB, liveAccent, activeT)
        drawSweepArc(canvas, cx, cy, rOuter, outerAngle, 108f, (if (isLightCabin) 2.6f else 2.2f) * density, outerShader, outerColor)
        drawSweepArc(canvas, cx, cy, rOuter, outerAngle + 178f, 68f, (if (isLightCabin) 2.2f else 1.8f) * density, outerShader, outerColor)
        drawNode(canvas, cx, cy, rOuter, outerAngle, 3.1f * density, outerColor)
        drawNode(canvas, cx, cy, rOuter, outerAngle + 178f, 2.2f * density, cGold)

        // Mid counter-rotating ring
        drawSweepArc(canvas, cx, cy, rMid, midAngle, 114f, (if (isLightCabin) 2.4f else 2.1f) * density, classicRingAShader, cRingA)
        drawSweepArc(canvas, cx, cy, rMid, midAngle + 195f, 56f, 1.7f * density, classicRingAShader, cRingA)
        drawNode(canvas, cx, cy, rMid, midAngle, 2.5f * density, cRingA)
        drawNode(canvas, cx, cy, rMid, midAngle + 195f, 2.1f * density, liveAccent)

        // Inner accent ring
        ringPaint.shader = null
        ringPaint.strokeWidth = (1.35f + 0.5f * activeT) * density
        ringPaint.color = ColorUtils.setAlphaComponent(liveAccent, (150 + 80 * activeT).toInt().coerceIn(0, 255))
        arcRect.set(cx - rInner, cy - rInner, cx + rInner, cy + rInner)
        canvas.drawArc(arcRect, innerAngle, 74f + 26f * physics.throughputBlend, false, ringPaint)
        drawNode(canvas, cx, cy, rInner, innerAngle + 74f + 26f * physics.throughputBlend, 1.9f * density, cGold)

        // CONNECTING energetic scanning arc
        if (connectT > 0.02f) {
            val scanDeg = Math.toDegrees(physics.scanRad).toFloat()
            drawSweepArc(
                canvas, cx, cy, rCore + 4.5f * density, scanDeg, 100f,
                2.6f * density, scanArcShader, liveAccent, (235 * connectT).toInt()
            )
        }

        // UDP / route-locked precision ticks around core
        if (lockT > 0.02f) {
            drawLockTicks(canvas, cx, cy, rCore + 5.5f * density, liveAccent, lockT)
        }

        if (isKirby) {
            fillPaint.color = cGold
            drawStar(canvas, cx + maxR * 0.78f, cy - maxR * 0.74f, 4.8f * density, 1.7f * density, 4, fillPaint)
            fillPaint.color = cRingB
            drawStar(canvas, cx - maxR * 0.80f, cy + maxR * 0.68f, 3.8f * density, 1.4f * density, 4, fillPaint)
        }

        // Sculpted 3D Dome Center Core (radial depth + curved specular highlight + Fresnel rim)
        drawSculptedCore(canvas, cx, cy, rCore, cCoreFill, liveAccent, activeT, degradedT, isKirby)

        // Typography (explicitly reset sizes & auto-fit to prevent overflow in every theme)
        drawCoreTypography(
            canvas = canvas,
            cx = cx,
            cy = cy,
            coreR = rCore,
            stateColor = when {
                degradedT > 0.35f -> cWarn
                activeT > 0.35f || connectT > 0.35f -> liveAccent
                else -> cCabinMuted
            },
            metricColor = cCabinText,
            subColor = cCabinMuted,
            baseStateSp = 9.8f,
            baseMetricSp = 16.5f,
            baseSubSp = 9.5f,
            yStateOff = if (isKirby) -11f else -14f,
            yMetricOff = if (isKirby) 6.5f else 6f,
            ySubOff = if (isKirby) 20f else 21.5f
        )
    }

    private fun drawSculptedCore(
        canvas: Canvas,
        cx: Float,
        cy: Float,
        rCore: Float,
        baseFill: Int,
        accent: Int,
        activeT: Float,
        degradedT: Float,
        isKirby: Boolean
    ) {
        if (abs(cachedDomeRadius - rCore) > 0.5f || abs(cachedDomeCx - cx) > 0.5f ||
            abs(cachedDomeCy - cy) > 0.5f || cachedDomeColor != baseFill
        ) {
            cachedDomeRadius = rCore
            cachedDomeCx = cx
            cachedDomeCy = cy
            cachedDomeColor = baseFill
            val centerHighlight = if (isLightCabin) {
                ColorUtils.blendARGB(baseFill, Color.WHITE, 0.35f)
            } else {
                ColorUtils.blendARGB(baseFill, Color.WHITE, 0.14f)
            }
            val edgeShadow = if (isLightCabin) {
                ColorUtils.blendARGB(baseFill, 0xFF94A3B8.toInt(), 0.22f)
            } else {
                ColorUtils.blendARGB(baseFill, Color.BLACK, 0.38f)
            }
            domeGrad = RadialGradient(
                cx - rCore * 0.24f, cy - rCore * 0.28f, rCore * 1.18f,
                intArrayOf(centerHighlight, baseFill, edgeShadow),
                floatArrayOf(0f, 0.62f, 1f),
                Shader.TileMode.CLAMP
            )
            topSpecularGrad = LinearGradient(
                cx, cy - rCore, cx, cy - rCore * 0.08f,
                intArrayOf(Color.argb(if (isLightCabin) 140 else 54, 255, 255, 255), Color.TRANSPARENT),
                null,
                Shader.TileMode.CLAMP
            )
        }

        domePaint.shader = domeGrad
        canvas.drawCircle(cx, cy, rCore, domePaint)

        // Subtle inner active energy bloom
        if (activeT > 0.01f || physics.pressValue > 0.01f) {
            val bloomA = (28f * activeT + 22f * physics.pressValue + 16f * degradedT).toInt().coerceIn(0, 90)
            glowPaint.color = ColorUtils.setAlphaComponent(accent, bloomA)
            canvas.drawCircle(cx, cy, rCore * 0.92f, glowPaint)
        }

        if (isKirby) {
            fillPaint.color = ColorUtils.setAlphaComponent(cGold, 30)
            drawStar(canvas, cx, cy, rCore * 0.62f, rCore * 0.27f, 5, fillPaint)
            fillPaint.color = cGold
            drawStar(canvas, cx, cy - 23f * density, 4.4f * density, 1.9f * density, 5, fillPaint)
        }

        // Curved top specular glass dome reflection
        specularPaint.shader = topSpecularGrad
        arcRect.set(cx - rCore * 0.78f, cy - rCore * 0.93f, cx + rCore * 0.78f, cy - rCore * 0.10f)
        canvas.drawOval(arcRect, specularPaint)

        // Crisp rim border (brightens on active & press)
        ringPaint.shader = null
        ringPaint.strokeWidth = (1.5f + 0.5f * activeT + 0.4f * physics.pressValue) * density
        ringPaint.color = when {
            degradedT > 0.3f -> accent
            activeT > 0.2f -> ColorUtils.blendARGB(cRingA, accent, activeT)
            isLightCabin -> cCabinBorder
            else -> ColorUtils.setAlphaComponent(cRingA, 155)
        }
        canvas.drawCircle(cx, cy, rCore, ringPaint)
    }

    // -------------------------------------------------------------------------
    // AppTheme.GLASS — Liquid Glass Optical Lens Sphere + Single-Pass Star Orbit
    // -------------------------------------------------------------------------

    private fun drawGalaxy(
        canvas: Canvas,
        x: Float,
        y: Float,
        r: Float,
        ice: Int,
        violet: Int,
        liveAccent: Int,
        activeT: Float,
        connectT: Float,
        degradedT: Float,
        lockT: Float
    ) {
        val phase = physics.phaseRad
        val spinDeg = Math.toDegrees(phase).toFloat()
        val pulse = sin(phase * 2.8).toFloat()
        val ringScale = physics.ringScale
        val coreScale = physics.coreScale

        // Ambient cosmic aura (shifts subtly warm when degraded)
        val auraRadius = r * (1.08f + 0.06f * pulse + 0.08f * activeT + 0.05f * physics.throughputBlend) * ringScale
        val auraAlpha = (168 + 68 * activeT + 25 * connectT + 20 * physics.pressValue).toInt().coerceIn(0, 255)
        glow(canvas, x, y, auraRadius, auraAlpha, degradedT)

        // Cached background stars (zero per-frame coordinate recomputation)
        for (i in 0 until STAR_COUNT) {
            fillPaint.color = if (starUseViolet[i]) violet else ice
            val twinkle = 108 + (84 * sin(phase * 2.1 + i * 0.73)).toInt()
            fillPaint.alpha = twinkle.coerceIn(30, 225)
            if (starIsFourPt[i]) {
                drawStar(canvas, starX[i], starY[i], density * 2.9f, density * 0.75f, 4, fillPaint)
            } else {
                canvas.drawCircle(starX[i], starY[i], starR[i], fillPaint)
            }
        }

        val wide = minOf(x * 0.93f, r * 1.66f) * ringScale
        val tilt = -18f + 5.5f * sin(phase * 0.65).toFloat()
        val flatten = 0.45f + 0.035f * cos(phase * 0.65).toFloat()
        val core = minOf(r * 0.55f, wide * 0.44f) * coreScale

        // 1. Far half of orbital rings (behind the liquid glass sphere)
        canvas.save()
        canvas.rotate(tilt, x, y)
        drawGalaxyOrbitHalf(canvas, x, y, wide, flatten, phase, near = false, ice = ice, violet = violet, activeT = activeT)
        canvas.restore()

        // 2. Counter-orbiting comet (SINGLE SweepGradient drawArc instead of 36 segmented arcs!)
        canvas.save()
        canvas.rotate(32f + 6.5f * pulse, x, y)
        drawCometSinglePass(canvas, x, y, wide * 0.84f, r * 0.67f * ringScale, 210f - spinDeg * 1.65f, violet)
        canvas.restore()

        // 3. Luminous Liquid Glass Optical Core Sphere (AGSL RuntimeShader on API 33+, layered fallback below)
        glow(canvas, x, y, core * (1.46f + 0.14f * activeT), (210 + 40 * activeT).toInt().coerceIn(0, 255), degradedT)
        drawLiquidGlassSphere(canvas, x, y, core, ice, violet, liveAccent, phase.toFloat(), activeT, connectT, degradedT)

        // CONNECTING energetic scan arc hugging the glass lens
        if (connectT > 0.02f) {
            val scanDeg = Math.toDegrees(physics.scanRad).toFloat()
            drawSweepArc(
                canvas, x, y, core + 4.2f * density, scanDeg, 112f,
                2.8f * density, scanArcShader, ice, (240 * connectT).toInt()
            )
        }

        // UDP / route-locked precision ticks around glass lens
        if (lockT > 0.02f) {
            drawLockTicks(canvas, x, y, core + 6.0f * density, ice, lockT)
        }

        // 4. Near half of orbital rings (sweeping gracefully across the lower glass hemisphere)
        canvas.save()
        canvas.rotate(tilt, x, y)
        drawGalaxyOrbitHalf(canvas, x, y, wide, flatten, phase, near = true, ice = ice, violet = violet, activeT = activeT)
        canvas.restore()

        // 5. Shockwave burst ring
        drawSurgeWave(canvas, x, y, core * 1.02f, r * 0.56f, ice)

        // 6. Crisp high-contrast inner typography (auto-sized & ellipsized)
        drawCoreTypography(
            canvas = canvas,
            cx = x,
            cy = y,
            coreR = core,
            stateColor = ColorUtils.blendARGB(ice, Color.WHITE, 0.18f),
            metricColor = Color.WHITE,
            subColor = 0xFFDCE5FF.toInt(),
            baseStateSp = 10.6f,
            baseMetricSp = 21f,
            baseSubSp = 9.8f,
            yStateOff = -19.5f,
            yMetricOff = 7f,
            ySubOff = 23.5f
        )
    }

    private fun drawLiquidGlassSphere(
        canvas: Canvas,
        cx: Float,
        cy: Float,
        coreR: Float,
        ice: Int,
        violet: Int,
        liveAccent: Int,
        phase: Float,
        activeT: Float,
        connectT: Float,
        degradedT: Float
    ) {
        val shader = ensureAgslOrbShader()
        if (Build.VERSION.SDK_INT >= 33 && shader is RuntimeShader) {
            shader.setFloatUniform("uCenter", cx, cy)
            shader.setFloatUniform("uRadius", coreR)
            shader.setFloatUniform("uUnit", density)
            shader.setFloatUniform("uPhase", phase)
            shader.setFloatUniform("uActive", activeT)
            shader.setFloatUniform("uConnect", connectT)
            shader.setFloatUniform("uDegraded", degradedT)
            shader.setFloatUniform("uPress", physics.pressValue)
            shader.setFloatUniform("uThroughput", physics.throughputBlend)
            shader.setFloatUniform(
                "uIce",
                Color.red(ice) / 255f,
                Color.green(ice) / 255f,
                Color.blue(ice) / 255f
            )
            shader.setFloatUniform(
                "uViolet",
                Color.red(violet) / 255f,
                Color.green(violet) / 255f,
                Color.blue(violet) / 255f
            )
            glassOrbPaint.shader = shader
            canvas.drawCircle(cx, cy, coreR + 3.5f * density, glassOrbPaint)
            return
        }

        // Graceful layered Canvas fallback for API 26–32
        fillPaint.color = 0xD80A1530.toInt()
        canvas.drawCircle(cx, cy, coreR, fillPaint)
        glow(canvas, cx, cy, coreR * 0.96f, (55 + 45 * activeT).toInt(), degradedT)

        // Upper curved glass meniscus specular reflection
        if (abs(cachedDomeRadius - coreR) > 0.5f || abs(cachedDomeCy - cy) > 0.5f) {
            cachedDomeRadius = coreR
            cachedDomeCy = cy
            topSpecularGrad = LinearGradient(
                cx, cy - coreR, cx, cy - coreR * 0.05f,
                intArrayOf(0x66FFFFFF, 0x00FFFFFF),
                null,
                Shader.TileMode.CLAMP
            )
        }
        specularPaint.shader = topSpecularGrad
        arcRect.set(cx - coreR * 0.78f, cy - coreR * 0.94f, cx + coreR * 0.78f, cy - coreR * 0.08f)
        canvas.drawOval(arcRect, specularPaint)

        // Soft top-left Fresnel rim arc
        ringPaint.shader = null
        arcRect.set(cx - coreR, cy - coreR, cx + coreR, cy + coreR)
        ringPaint.color = ColorUtils.setAlphaComponent(liveAccent, 185)
        ringPaint.strokeWidth = 1.6f * density
        canvas.drawArc(arcRect, 192f, 134f, false, ringPaint)
        ringPaint.color = ColorUtils.setAlphaComponent(violet, 115)
        ringPaint.strokeWidth = 1.1f * density
        canvas.drawArc(arcRect, 20f, 120f, false, ringPaint)
    }

    private fun drawGalaxyOrbitHalf(
        canvas: Canvas,
        x: Float,
        y: Float,
        radius: Float,
        flatten: Float,
        phase: Double,
        near: Boolean,
        ice: Int,
        violet: Int,
        activeT: Float
    ) {
        val start = if (near) 0f else 180f
        for (band in 0..2) {
            val rx = radius * (0.76f + band * 0.11f)
            val ry = rx * flatten
            val tint = if (band == 1) ice else violet
            arcRect.set(x - rx, y - ry, x + rx, y + ry)

            // 2-layer soft ribbon track (down from 4 stacked layers)
            ringPaint.shader = null
            ringPaint.color = tint
            ringPaint.alpha = if (near) (82 + (28 * activeT).toInt()) else 44
            ringPaint.strokeWidth = density * (if (near) 1.6f else 1.1f)
            canvas.drawArc(arcRect, start, 180f, false, ringPaint)
            ringPaint.alpha = if (near) 26 else 14
            ringPaint.strokeWidth = density * (if (near) 4.4f else 2.8f)
            canvas.drawArc(arcRect, start, 180f, false, ringPaint)

            // Continuous orbital stream head (integer multipliers prevent seam discontinuity)
            val head = phase * (3.0 - band * 0.65) + band * 2.15
            val c = cos(head).toFloat()
            val s = sin(head).toFloat()

            // Stardust belt along elliptical orbit
            var count = 0
            val spreadScaleX = radius * 0.13f
            val spreadScaleY = radius * 0.16f
            for (i in 0 until DUST_COUNT) {
                val depth = dustX[i] * s + dustY[i] * c
                if ((depth >= 0f) != near) continue
                val sp = dustSpread[i]
                dustBuf[count++] = x + (dustX[i] * c - dustY[i] * s) * (rx + sp * spreadScaleX)
                dustBuf[count++] = y + depth * ry + sp * spreadScaleY
            }
            ringPaint.strokeWidth = density * (if (near) 1.15f else 0.75f)
            ringPaint.alpha = if (near) (145 + (35 * activeT).toInt()).coerceAtMost(215) else 86
            canvas.drawPoints(dustBuf, 0, count, ringPaint)

            // Smooth tapered luminous trail — 1 single SweepGradient drawArc (was 27 drawArcs!)
            val headDeg = Math.toDegrees(head).toFloat()
            val normHead = ((headDeg % 360f) + 360f) % 360f
            val trailSpan = 72f + 24f * physics.throughputBlend
            val halfStart = if (near) 0f else 180f
            val halfEnd = if (near) 180f else 360f
            val segStart = normHead - trailSpan
            val segEnd = normHead
            // Draw clipped intersection(s) with the current half (handles 0°/360° wrap cleanly)
            val shader = if (band == 1) iceTrailShader else violetTrailShader
            drawEllipticalTrailSegment(canvas, x, y, rx, ry, normHead, segStart, segEnd, halfStart, halfEnd, shader, tint, near)
            if (segStart < 0f) {
                drawEllipticalTrailSegment(canvas, x, y, rx, ry, normHead, segStart + 360f, 360f, halfStart, halfEnd, shader, tint, near)
            }

            // Leading orbital star node
            val depth = sin(head)
            if ((depth >= 0.0) == near) {
                val px = x + (rx * cos(head)).toFloat()
                val py = y + (ry * depth).toFloat()
                val size = density * (1.0f + 0.42f * depth.toFloat())
                glow(canvas, px, py, size * 15.5f, 240, physics.degradedBlend * 0.4f)
                fillPaint.color = Color.WHITE
                fillPaint.alpha = 255
                canvas.drawCircle(px, py, size * 2.15f, fillPaint)
                drawStar(canvas, px, py, size * 7.5f, size * 0.95f, 4, fillPaint)
            }
        }
    }

    private fun drawEllipticalTrailSegment(
        canvas: Canvas,
        x: Float,
        y: Float,
        rx: Float,
        ry: Float,
        headDeg: Float,
        segStart: Float,
        segEnd: Float,
        halfStart: Float,
        halfEnd: Float,
        shader: SweepGradient?,
        fallbackColor: Int,
        near: Boolean
    ) {
        val s = maxOf(segStart, halfStart)
        val e = minOf(segEnd, halfEnd)
        if (e <= s + 0.5f) return
        arcRect.set(x - rx, y - ry, x + rx, y + ry)
        if (shader != null) {
            shaderMatrix.reset()
            shaderMatrix.setRotate(headDeg, x, y)
            if (rx > 1f) shaderMatrix.postScale(1f, ry / rx, x, y)
            shader.setLocalMatrix(shaderMatrix)
            trailPaint.shader = shader
            trailPaint.alpha = if (near) 245 else 150
        } else {
            trailPaint.shader = null
            trailPaint.color = fallbackColor
            trailPaint.alpha = if (near) 210 else 120
        }
        trailPaint.strokeWidth = density * (if (near) 2.9f else 1.75f)
        canvas.drawArc(arcRect, s, e - s, false, trailPaint)
    }

    private fun drawCometSinglePass(
        canvas: Canvas,
        x: Float,
        y: Float,
        rx: Float,
        ry: Float,
        angleDeg: Float,
        color: Int
    ) {
        arcRect.set(x - rx, y - ry, x + rx, y + ry)
        ringPaint.shader = null
        ringPaint.color = color
        ringPaint.alpha = 56
        ringPaint.strokeWidth = density * 0.95f
        canvas.drawOval(arcRect, ringPaint)

        // Single-pass tapered SweepGradient comet tail (counter-clockwise trailing behind head)
        val sweep = 104f
        val shader = cometTrailShader
        if (shader != null) {
            shaderMatrix.reset()
            // Mirror sweep gradient for reverse direction comet, then warp to exact ellipse aspect ratio
            shaderMatrix.setScale(1f, -1f, x, y)
            shaderMatrix.postRotate(angleDeg, x, y)
            if (rx > 1f) shaderMatrix.postScale(1f, ry / rx, x, y)
            shader.setLocalMatrix(shaderMatrix)
            trailPaint.shader = shader
            trailPaint.alpha = 238
        } else {
            trailPaint.shader = null
            trailPaint.color = color
            trailPaint.alpha = 200
        }
        trailPaint.strokeWidth = density * 2.4f
        canvas.drawArc(arcRect, angleDeg, sweep, false, trailPaint)

        val rad = Math.toRadians(angleDeg.toDouble())
        val px = x + rx * cos(rad).toFloat()
        val py = y + ry * sin(rad).toFloat()
        glow(canvas, px, py, density * 15f, 245, physics.degradedBlend * 0.35f)
        fillPaint.color = color
        fillPaint.alpha = 255
        canvas.drawCircle(px, py, density * 3.3f, fillPaint)
        fillPaint.color = Color.WHITE
        canvas.drawCircle(px, py, density * 2.0f, fillPaint)
        drawStar(canvas, px, py, density * 6.8f, density * 0.95f, 4, fillPaint)
    }

    // -------------------------------------------------------------------------
    // Shared Helpers
    // -------------------------------------------------------------------------

    private fun drawSweepArc(
        canvas: Canvas,
        cx: Float,
        cy: Float,
        radius: Float,
        headDeg: Float,
        sweepDeg: Float,
        strokeWidthPx: Float,
        shader: SweepGradient?,
        fallbackColor: Int,
        alpha: Int = 255
    ) {
        arcRect.set(cx - radius, cy - radius, cx + radius, cy + radius)
        if (shader != null) {
            shaderMatrix.reset()
            shaderMatrix.setRotate(headDeg, cx, cy)
            shader.setLocalMatrix(shaderMatrix)
            trailPaint.shader = shader
            trailPaint.alpha = alpha.coerceIn(0, 255)
        } else {
            trailPaint.shader = null
            trailPaint.color = fallbackColor
            trailPaint.alpha = alpha.coerceIn(0, 255)
        }
        trailPaint.strokeWidth = strokeWidthPx
        canvas.drawArc(arcRect, headDeg - sweepDeg, sweepDeg, false, trailPaint)
    }

    private fun drawSurgeWave(canvas: Canvas, cx: Float, cy: Float, startR: Float, travelR: Float, color: Int) {
        val p = physics.surgeProgress
        if (p >= 1f) return
        // Cubic ease-out expansion
        val eased = 1f - (1f - p) * (1f - p) * (1f - p)
        val sr = startR + travelR * eased
        val alpha = ((1f - eased) * 230f).toInt().coerceIn(0, 255)
        ringPaint.shader = null
        ringPaint.strokeWidth = (3.4f - 2.4f * eased) * density
        ringPaint.color = ColorUtils.setAlphaComponent(color, alpha)
        canvas.drawCircle(cx, cy, sr, ringPaint)

        // Subtle secondary inner echo ripple
        if (p > 0.14f) {
            val p2 = ((p - 0.14f) / 0.86f).coerceIn(0f, 1f)
            val e2 = 1f - (1f - p2) * (1f - p2)
            ringPaint.strokeWidth = (1.8f - 1.2f * e2) * density
            ringPaint.color = ColorUtils.setAlphaComponent(Color.WHITE, ((1f - e2) * 110f).toInt().coerceIn(0, 255))
            canvas.drawCircle(cx, cy, startR + travelR * 0.72f * e2, ringPaint)
        }
    }

    private fun drawLockTicks(canvas: Canvas, cx: Float, cy: Float, radius: Float, color: Int, lockT: Float) {
        ringPaint.shader = null
        ringPaint.strokeWidth = 1.4f * density
        ringPaint.color = ColorUtils.setAlphaComponent(color, (150 * lockT).toInt().coerceIn(0, 255))
        arcRect.set(cx - radius, cy - radius, cx + radius, cy + radius)
        val baseAngle = Math.toDegrees(physics.phaseRad * 0.25).toFloat()
        for (i in 0 until 4) {
            canvas.drawArc(arcRect, baseAngle + i * 90f - 12f, 24f, false, ringPaint)
        }
    }

    private fun drawCoreTypography(
        canvas: Canvas,
        cx: Float,
        cy: Float,
        coreR: Float,
        stateColor: Int,
        metricColor: Int,
        subColor: Int,
        baseStateSp: Float,
        baseMetricSp: Float,
        baseSubSp: Float,
        yStateOff: Float,
        yMetricOff: Float,
        ySubOff: Float
    ) {
        statePaint.color = stateColor
        statePaint.textSize = baseStateSp * density

        val maxMetricWidth = coreR * 1.66f
        val idealMetricSize = minOf(
            baseMetricSp * density,
            maxMetricWidth / maxOf(1, metricLabel.length) / 0.62f
        ).coerceAtLeast(11f * density)
        metricPaint.color = metricColor
        metricPaint.textSize = idealMetricSize
        if (cachedMetricWidth != maxMetricWidth || cachedMetricLabel != metricLabel || cachedMetricSize != idealMetricSize) {
            cachedMetricWidth = maxMetricWidth
            cachedMetricLabel = metricLabel
            cachedMetricSize = idealMetricSize
            cachedMetricText = TextUtils.ellipsize(
                metricLabel, metricPaint, maxMetricWidth, TextUtils.TruncateAt.END
            ).toString()
        }

        val maxSubWidth = coreR * 1.58f
        subPaint.color = subColor
        subPaint.textSize = baseSubSp * density
        if (cachedSubWidth != maxSubWidth || cachedSubLabel != subLabel) {
            cachedSubWidth = maxSubWidth
            cachedSubLabel = subLabel
            cachedSubText = TextUtils.ellipsize(
                subLabel, subPaint, maxSubWidth, TextUtils.TruncateAt.END
            ).toString()
        }

        canvas.drawText(stateLabel, cx, cy + yStateOff * density, statePaint)
        canvas.drawText(cachedMetricText, cx, cy + yMetricOff * density, metricPaint)
        canvas.drawText(cachedSubText, cx, cy + ySubOff * density, subPaint)
    }

    private fun glow(canvas: Canvas, x: Float, y: Float, radius: Float, opacity: Int, warnMix: Float = 0f) {
        canvas.save()
        canvas.translate(x, y)
        canvas.scale(radius, radius)
        val mainAlpha = (opacity * (1f - warnMix * 0.7f)).toInt().coerceIn(0, 255)
        if (mainAlpha > 0) {
            auraPaint.alpha = mainAlpha
            canvas.drawCircle(0f, 0f, 1f, auraPaint)
        }
        if (warnMix > 0.02f) {
            warnAuraPaint.alpha = (opacity * warnMix).toInt().coerceIn(0, 255)
            canvas.drawCircle(0f, 0f, 1f, warnAuraPaint)
        }
        canvas.restore()
    }

    private fun drawStar(canvas: Canvas, cx: Float, cy: Float, outerR: Float, innerR: Float, points: Int, paint: Paint) {
        starPath.reset()
        val total = points * 2
        for (i in 0 until total) {
            val angle = -PI / 2.0 + i * (2.0 * PI / total)
            val r = if (i % 2 == 0) outerR else innerR
            val sx = cx + (cos(angle) * r).toFloat()
            val sy = cy + (sin(angle) * r).toFloat()
            if (i == 0) starPath.moveTo(sx, sy) else starPath.lineTo(sx, sy)
        }
        starPath.close()
        canvas.drawPath(starPath, paint)
    }

    private fun drawNode(canvas: Canvas, cx: Float, cy: Float, radius: Float, deg: Float, dotR: Float, color: Int) {
        val rad = Math.toRadians(deg.toDouble())
        val nx = cx + (cos(rad) * radius).toFloat()
        val ny = cy + (sin(rad) * radius).toFloat()
        glowPaint.color = ColorUtils.setAlphaComponent(color, 82)
        canvas.drawCircle(nx, ny, dotR * 2.15f, glowPaint)
        fillPaint.color = color
        fillPaint.alpha = 255
        canvas.drawCircle(nx, ny, dotR, fillPaint)
    }

    companion object {
        private const val STAR_COUNT = 46
        private const val DUST_COUNT = 220

        /**
         * Dedicated Liquid Glass 3D Optical Orb AGSL RuntimeShader (API 33+).
         *
         * Synthesizes a tactile crystal-glass lens sphere with:
         * - Analytic spherical dome normal & Fresnel specular rim
         * - Chromatic prism edge refraction (ice cyan <-> iris violet)
         * - Curved upper meniscus specular reflection & subtle moving internal caustic
         * - Live subsurface core glow responding to active, connecting, degraded, press & throughput
         */
        private const val ORB_GLASS_AGSL = """
uniform float2 uCenter;
uniform float uRadius;
uniform float uUnit;
uniform float uPhase;
uniform float uActive;
uniform float uConnect;
uniform float uDegraded;
uniform float uPress;
uniform float uThroughput;
uniform float3 uIce;
uniform float3 uViolet;

half4 main(float2 px) {
    float2 local = px - uCenter;
    float r = max(uRadius, 1.0);
    float d = length(local);
    float aa = max(1.1, 0.85 * uUnit);
    float mask = 1.0 - smoothstep(r - aa, r + aa, d);

    // Subtle soft outer glass halo just outside the sphere boundary
    float outerHalo = exp(-pow(max(d - r, 0.0) / max(2.8 * uUnit, 1.0), 2.0)) * (0.28 + 0.24 * uActive + 0.16 * uPress);
    if (mask <= 0.001) {
        float3 haloCol = mix(uIce, uViolet, 0.35);
        return half4(haloCol * outerHalo, outerHalo);
    }

    float2 p = local / r;
    float r2 = dot(p, p);
    float z = sqrt(max(1.0 - r2, 0.0001));
    float3 n = normalize(float3(p.x, p.y, z));

    // Deep obsidian-sapphire translucent glass interior
    float3 deepBase = float3(0.038, 0.072, 0.175);
    float3 midGlass = mix(float3(0.068, 0.145, 0.305), uIce * 0.42, 0.24 + 0.22 * uActive);
    float radial = clamp(length(p), 0.0, 1.0);
    float3 col = mix(midGlass, deepBase, smoothstep(0.10, 0.96, radial));

    // Rotating internal optical caustic wave inside the glass dome
    float2 lightDir = float2(cos(uPhase * 0.55 - 1.15), sin(uPhase * 0.55 - 1.15));
    float causticBand = exp(-pow((dot(p, lightDir) - 0.18) * 3.0, 2.0)) * (1.0 - radial * 0.55);
    col += mix(uIce, uViolet, 0.42) * causticBand * (0.14 + 0.18 * uActive + 0.14 * uConnect + 0.10 * uThroughput);

    // Subsurface core radiance blooming on active / press / connecting
    float coreBloom = exp(-r2 * 2.6) * (0.12 + 0.26 * uActive + 0.22 * uConnect + 0.20 * uPress + 0.12 * uThroughput);
    col += mix(uIce, float3(1.0, 0.78, 0.34), uDegraded * 0.75) * coreBloom;

    // Chromatic Fresnel edge refraction (prismatic glass bevel)
    float fresnel = pow(clamp(1.0 - z, 0.0, 1.0), 2.55);
    float edgeSplit = clamp(0.5 + 0.5 * dot(normalize(p + float2(0.0001, 0.0)), float2(-0.62, -0.78)), 0.0, 1.0);
    float3 prismCol = mix(uViolet, uIce, edgeSplit);
    prismCol = mix(prismCol, float3(1.0, 0.80, 0.38), uDegraded * 0.65);
    col += prismCol * fresnel * (0.58 + 0.42 * uActive + 0.26 * uPress);

    // Crisp 1.2dp glass rim hairline highlight (brightest along upper-left specular arc)
    float rimPx = abs(d - (r - 0.9 * uUnit));
    float rimLine = 1.0 - smoothstep(0.0, 1.45 * uUnit, rimPx);
    float topArc = smoothstep(-0.35, 0.92, -p.y * 0.82 - p.x * 0.42);
    float botArc = smoothstep(0.10, 0.95, p.y * 0.78 + p.x * 0.35);
    col += mix(prismCol, float3(1.0), 0.55) * rimLine * (0.28 + 0.68 * topArc + 0.25 * botArc);

    // Apple Liquid Glass curved top meniscus glossy dome reflection
    float2 specP = float2(p.x / 0.76, (p.y + 0.50) / 0.34);
    float specOval = 1.0 - smoothstep(0.45, 1.05, length(specP));
    float specFade = smoothstep(-0.12, -0.82, p.y);
    col += float3(0.92, 0.97, 1.0) * specOval * specFade * (0.22 + 0.08 * uPress);

    // Bottom warm-violet internal bounce caustic
    float botBounce = smoothstep(0.25, 0.92, p.y) * smoothstep(0.55, 0.98, radial);
    col += mix(uViolet, uIce, 0.35) * botBounce * (0.24 + 0.16 * uActive);

    col = clamp(col, float3(0.0), float3(1.0));
    float sphereA = clamp(0.90 + 0.08 * fresnel + 0.02 * uActive, 0.0, 1.0);
    float haloA = outerHalo * (1.0 - mask);
    float finalA = clamp(mask * sphereA + haloA, 0.0, 1.0);
    float3 premulRgb = col * (mask * sphereA) + mix(uIce, uViolet, 0.35) * haloA;
    return half4(premulRgb, finalA);
}
"""
    }
}
