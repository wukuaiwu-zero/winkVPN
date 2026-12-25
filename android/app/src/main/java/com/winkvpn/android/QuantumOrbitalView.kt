package com.winkvpn.android

import android.animation.ValueAnimator
import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Path
import android.graphics.RadialGradient
import android.graphics.Shader
import android.graphics.RectF
import android.graphics.Typeface
import android.view.HapticFeedbackConstants
import android.view.View
import android.view.animation.DecelerateInterpolator
import android.view.animation.LinearInterpolator
import kotlin.math.cos
import kotlin.math.sin

internal class QuantumOrbitalView(context: Context) : View(context) {

    var onActionClick: (() -> Unit)? = null

    private var active = false
    private var stateLabel = "网关待机"
    private var metricLabel = "READY"
    private var subLabel = "-- ms · 未测"

    private var spinDeg = 0f
    private var surgeProgress = 1f
    private var spinAnimator: ValueAnimator? = null
    private var surgeAnimator: ValueAnimator? = null

    private val density = context.resources.displayMetrics.density
    private val arcRect = RectF()
    private val starPath = Path()

    private val trackPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeWidth = 1.2f * density
    }
    private val ringPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeCap = Paint.Cap.ROUND
    }
    private val fillPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.FILL
    }
    private val glowPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.FILL
    }
    private val statePaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        textAlign = Paint.Align.CENTER
        textSize = 9.5f * density
        typeface = Typeface.DEFAULT_BOLD
    }
    private val metricPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        textAlign = Paint.Align.CENTER
        textSize = 15.5f * density
        typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
        color = Color.WHITE
    }
    private val subPaint = android.text.TextPaint(Paint.ANTI_ALIAS_FLAG).apply {
        textAlign = Paint.Align.CENTER
        textSize = 9.5f * density
        typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
    }

    init {
        isClickable = true
        isFocusable = true
        setOnClickListener {
            performHapticFeedback(HapticFeedbackConstants.CONTEXT_CLICK)
            onActionClick?.invoke()
        }
    }

    fun setState(isActive: Boolean, title: String, metric: String, subtitle: String) {
        contentDescription = "$title，$metric，$subtitle"
        active = isActive
        stateLabel = title
        metricLabel = metric
        subLabel = subtitle
        invalidate()
    }

    fun triggerSurge() {
        surgeAnimator?.cancel()
        surgeAnimator = ValueAnimator.ofFloat(0f, 1f).apply {
            duration = 620L
            interpolator = DecelerateInterpolator()
            addUpdateListener { anim ->
                surgeProgress = anim.animatedValue as Float
                invalidate()
            }
            start()
        }
    }

    override fun onVisibilityAggregated(isVisible: Boolean) {
        super.onVisibilityAggregated(isVisible)
        if (isVisible) startSpin() else stopSpin()
    }

    override fun onDetachedFromWindow() {
        stopSpin()
        surgeAnimator?.cancel()
        surgeAnimator = null
        surgeProgress = 1f
        super.onDetachedFromWindow()
    }

    private fun startSpin() {
        if (!ValueAnimator.areAnimatorsEnabled() || spinAnimator?.isRunning == true) return
        spinAnimator = ValueAnimator.ofFloat(0f, 360f).apply {
            duration = 14000L
            repeatCount = ValueAnimator.INFINITE
            interpolator = LinearInterpolator()
            addUpdateListener { anim ->
                spinDeg = anim.animatedValue as Float
                invalidate()
            }
            start()
            currentPlayTime = (spinDeg / 360f * duration).toLong()
        }
    }

    private fun stopSpin() {
        spinAnimator?.cancel()
        spinAnimator = null
    }

    override fun onDraw(canvas: Canvas) {
        super.onDraw(canvas)
        val cx = width / 2f
        val cy = height / 2f
        val maxR = minOf(cx, cy) - 6f * density
        if (maxR <= 10f) return

        val ringA = Color.parseColor(P.ORB_RING_A)
        val ringB = Color.parseColor(P.ORB_RING_B)
        val gold = Color.parseColor(P.ORB_GOLD)
        val activeColor = Color.parseColor(P.ORB_ACTIVE)
        val isLightCabin = !P.IS_CABIN_DARK
        val isKirby = ThemeStore.currentTheme == AppTheme.KIRBY

        if (ThemeStore.currentTheme == AppTheme.GLASS) {
            drawGalaxy(canvas, cx, cy, maxR, if (active) activeColor else ringA, ringB)
            return
        }

        // Soft ambient halo behind dial
        val haloColor = if (active) activeColor else ringA
        glowPaint.color = Color.argb(if (active) 46 else 26, Color.red(haloColor), Color.green(haloColor), Color.blue(haloColor))
        canvas.drawCircle(cx, cy, maxR * 0.96f, glowPaint)

        // Concentric guide tracks
        val rOuter = maxR * 0.92f
        val rMid = maxR * 0.79f
        val rInner = maxR * 0.68f
        val rCore = maxR * 0.62f

        trackPaint.color = Color.parseColor(P.ORB_TRACK)
        canvas.drawCircle(cx, cy, rOuter, trackPaint)
        canvas.drawCircle(cx, cy, rMid, trackPaint)

        // Surge burst ring
        if (surgeProgress < 1f) {
            val sr = rCore + (maxR * 0.45f) * surgeProgress
            val alpha = ((1f - surgeProgress) * 210f).toInt().coerceIn(0, 255)
            ringPaint.strokeWidth = (3.2f - 2.4f * surgeProgress) * density
            ringPaint.color = Color.argb(alpha, Color.red(activeColor), Color.green(activeColor), Color.blue(activeColor))
            canvas.drawCircle(cx, cy, sr, ringPaint)
        }

        val speedMul = if (active) 2f else 1f
        val outerAngle = spinDeg * speedMul
        val midAngle = -spinDeg * 1.45f * speedMul
        val innerAngle = spinDeg * 2.1f * speedMul

        // Outer ring arcs + orbiting nodes
        ringPaint.strokeWidth = (if (isLightCabin) 2.5f else 2.0f) * density
        ringPaint.color = if (active) activeColor else ringB
        arcRect.set(cx - rOuter, cy - rOuter, cx + rOuter, cy + rOuter)
        canvas.drawArc(arcRect, outerAngle, 92f, false, ringPaint)
        canvas.drawArc(arcRect, outerAngle + 168f, 52f, false, ringPaint)
        drawNode(canvas, cx, cy, rOuter, outerAngle + 92f, 3.0f * density, ringB)
        drawNode(canvas, cx, cy, rOuter, outerAngle + 280f, 2.2f * density, gold)

        // Mid counter-rotating ring
        ringPaint.strokeWidth = (if (isLightCabin) 2.3f else 2.1f) * density
        ringPaint.color = ringA
        arcRect.set(cx - rMid, cy - rMid, cx + rMid, cy + rMid)
        canvas.drawArc(arcRect, midAngle, 108f, false, ringPaint)
        canvas.drawArc(arcRect, midAngle + 205f, 44f, false, ringPaint)
        drawNode(canvas, cx, cy, rMid, midAngle, 2.5f * density, ringA)
        drawNode(canvas, cx, cy, rMid, midAngle + 205f, 2.2f * density, activeColor)

        // Inner accent ring
        ringPaint.strokeWidth = 1.3f * density
        ringPaint.color = Color.argb(180, Color.red(activeColor), Color.green(activeColor), Color.blue(activeColor))
        arcRect.set(cx - rInner, cy - rInner, cx + rInner, cy + rInner)
        canvas.drawArc(arcRect, innerAngle, 68f, false, ringPaint)
        drawNode(canvas, cx, cy, rInner, innerAngle + 68f, 1.8f * density, gold)

        if (isKirby) {
            fillPaint.color = gold
            drawStar(canvas, cx + maxR * 0.78f, cy - maxR * 0.74f, 4.8f * density, 1.7f * density, 4, fillPaint)
            fillPaint.color = ringB
            drawStar(canvas, cx - maxR * 0.80f, cy + maxR * 0.68f, 3.8f * density, 1.4f * density, 4, fillPaint)
        }

        // Center Core Circle
        fillPaint.color = Color.parseColor(P.ORB_CORE_FILL)
        canvas.drawCircle(cx, cy, rCore, fillPaint)
        if (isKirby) {
            fillPaint.color = Color.argb(28, Color.red(gold), Color.green(gold), Color.blue(gold))
            drawStar(canvas, cx, cy, rCore * 0.62f, rCore * 0.27f, 5, fillPaint)
            fillPaint.color = gold
            drawStar(canvas, cx, cy - 22f * density, 4.6f * density, 2.0f * density, 5, fillPaint)
        }
        ringPaint.strokeWidth = 1.5f * density
        ringPaint.color = when {
            active -> activeColor
            isLightCabin -> Color.parseColor(P.CABIN_BORDER)
            else -> Color.argb(145, Color.red(ringA), Color.green(ringA), Color.blue(ringA))
        }
        canvas.drawCircle(cx, cy, rCore, ringPaint)

        // Inner Typography
        statePaint.color = if (active) activeColor else Color.parseColor(P.CABIN_MUTED)
        metricPaint.color = Color.parseColor(P.CABIN_TEXT)
        subPaint.color = Color.parseColor(P.CABIN_MUTED)
        if (isKirby) {
            canvas.drawText(stateLabel, cx, cy - 10.5f * density, statePaint)
            canvas.drawText(metricLabel, cx, cy + 6.5f * density, metricPaint)
            canvas.drawText(subLabel, cx, cy + 19.5f * density, subPaint)
        } else {
            canvas.drawText(stateLabel, cx, cy - 13f * density, statePaint)
            canvas.drawText(metricLabel, cx, cy + 6f * density, metricPaint)
            canvas.drawText(subLabel, cx, cy + 21f * density, subPaint)
        }
    }

    // Unit-radius gradient scaled in canvas space, shared by the core and comet heads.
    private val aura = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        shader = RadialGradient(0f, 0f, 1f, intArrayOf(0xFF8EEFFF.toInt(), 0x995D8BFF.toInt(),
            0x446F53F9, 0x006F53F9), null, Shader.TileMode.CLAMP)
    }

    private fun glow(canvas: Canvas, x: Float, y: Float, radius: Float, opacity: Int) {
        canvas.save()
        canvas.translate(x, y)
        canvas.scale(radius, radius)
        aura.alpha = opacity
        canvas.drawCircle(0f, 0f, 1f, aura)
        canvas.restore()
    }

    private fun drawGalaxy(canvas: Canvas, x: Float, y: Float, r: Float, ice: Int, violet: Int) {
        val phase = Math.toRadians(spinDeg.toDouble())
        val pulse = sin(phase * 4).toFloat()
        val speed = if (active) 2 else 1
        glow(canvas, x, y, r * (1.1f + .06f * pulse), if (active) 245 else 180)
        for (i in 1..58) {
            val px = width * ((i * 137 % 293) / 293f)
            val py = height * ((i * 71 % 211) / 211f)
            fillPaint.color = if (i % 3 == 0) violet else ice
            fillPaint.alpha = 115 + (90 * sin(phase * 3 + i)).toInt()
            if (i % 9 == 0) drawStar(canvas, px, py, density * 3, density * .8f, 4, fillPaint)
            else canvas.drawCircle(px, py, density * (.45f + i % 4 * .18f), fillPaint)
        }
        val wide = minOf(x * .93f, r * 1.65f)
        val tilt = -18f + 6f * sin(phase).toFloat()
        val flatten = .46f + .04f * cos(phase).toFloat()
        val core = minOf(r * .54f, wide * .43f)
        // Far half passes behind the eclipsed core, near half sweeps across its lower edge.
        canvas.save()
        canvas.rotate(tilt, x, y)
        orbit(canvas, x, y, wide, flatten, phase * speed, false, ice, violet)
        canvas.restore()
        canvas.save()
        canvas.rotate(32f + 8f * pulse, x, y)
        comet(canvas, x, y, wide * .85f, r * .68f, 210 - spinDeg * speed * 2, violet, -1)
        canvas.restore()
        glow(canvas, x, y, core * 1.48f, 230)
        fillPaint.color = 0xFF09132B.toInt()
        canvas.drawCircle(x, y, core, fillPaint)
        glow(canvas, x, y, core, 48)
        arcRect.set(x - core, y - core, x + core, y + core)
        for (i in 1..6) {
            ringPaint.color = ice
            ringPaint.alpha = 185 / i
            ringPaint.strokeWidth = density * i * i * .45f
            canvas.drawArc(arcRect, 188f + 12f * pulse, 136f, false, ringPaint)
        }
        canvas.save()
        canvas.rotate(tilt, x, y)
        orbit(canvas, x, y, wide, flatten, phase * speed, true, ice, violet)
        canvas.restore()
        if (surgeProgress < 1f) {
            ringPaint.color = ice
            ringPaint.alpha = ((1f - surgeProgress) * 240).toInt()
            ringPaint.strokeWidth = density * 3
            canvas.drawCircle(x, y, r * (.56f + surgeProgress * .48f), ringPaint)
        }
        statePaint.color = ice
        subPaint.color = 0xFFD5DDF9.toInt()
        statePaint.textSize = 11f * density
        metricPaint.textSize = minOf(22f * density, core * 1.56f / maxOf(1, metricLabel.length) / .64f)
        canvas.drawText(stateLabel, x, y - 19 * density, statePaint)
        canvas.drawText(metricLabel, x, y + 7 * density, metricPaint)
        subPaint.textSize = 10f * density
        if (cachedWidth != core || cachedLabel != subLabel) {
            cachedWidth = core
            cachedLabel = subLabel
            detail = android.text.TextUtils.ellipsize(subLabel, subPaint, core * 1.65f,
                android.text.TextUtils.TruncateAt.END).toString()
        }
        canvas.drawText(detail, x, y + 23 * density, subPaint)
    }


    private var cachedWidth = 0f
    private var cachedLabel = ""
    private var detail = ""
    private val dustX = FloatArray(480) { cos(it * 2.399963).toFloat() }
    private val dustY = FloatArray(480) { sin(it * 2.399963).toFloat() }
    private val dust = FloatArray(480 * 2)

    private fun orbit(canvas: Canvas, x: Float, y: Float, radius: Float, flatten: Float,
                      phase: Double, near: Boolean, ice: Int, violet: Int) {
        val start = if (near) 0f else 180f
        for (band in 0..2) {
            val rx = radius * (.76f + band * .11f)
            val ry = rx * flatten
            val tint = if (band == 1) ice else violet
            arcRect.set(x - rx, y - ry, x + rx, y + ry)
            ringPaint.color = tint
            for (layer in 0..3) {
                ringPaint.alpha = (if (near) 132 else 68) shr layer
                ringPaint.strokeWidth = density * (.65f + layer * layer * .94f)
                canvas.drawArc(arcRect, start, 180f, false, ringPaint)
            }
            // Integer revolution counts keep every stream continuous at the animation seam.
            val head = phase * (4 - band) + band * 2.2
            var count = 0
            val c = cos(head).toFloat()
            val s = sin(head).toFloat()
            for (i in dustX.indices) {
                val depth = dustX[i] * s + dustY[i] * c
                if ((depth >= 0) != near) continue
                val spread = ((i * 139 % 311) / 311f - .5f)
                dust[count++] = x + (dustX[i] * c - dustY[i] * s) * (rx + spread * radius * .14f)
                dust[count++] = y + (depth * ry + spread * radius * .18f).toFloat()
            }
            ringPaint.strokeWidth = density * (if (near) 1.05f else .7f)
            ringPaint.alpha = if (near) 156 else 92
            canvas.drawPoints(dust, 0, count, ringPaint)
            for (i in 0..26) {
                val angle = head - (26 - i) * .052
                if ((sin(angle) >= 0) != near) continue
                ringPaint.strokeWidth = density * (.4f + i * (if (near) .115f else .062f))
                ringPaint.alpha = 15 + i * 9
                canvas.drawArc(arcRect, Math.toDegrees(angle).toFloat() - 3f, 3.2f, false, ringPaint)
            }
            val depth = sin(head)
            if ((depth >= 0) != near) continue
            val px = x + (rx * cos(head)).toFloat()
            val py = y + (ry * depth).toFloat()
            val size = density * (1f + .45f * depth.toFloat())
            glow(canvas, px, py, size * 17, 255)
            fillPaint.color = Color.WHITE
            canvas.drawCircle(px, py, size * 2.2f, fillPaint)
            drawStar(canvas, px, py, size * 8, size, 4, fillPaint)
        }
    }

    private fun comet(canvas: Canvas, x: Float, y: Float, rx: Float, ry: Float, angle: Float, color: Int, direction: Int = 1) {
        arcRect.set(x - rx, y - ry, x + rx, y + ry)
        ringPaint.color = color
        ringPaint.alpha = 68
        ringPaint.strokeWidth = density
        canvas.drawOval(arcRect, ringPaint)
        for (i in 0 until 36) {
            ringPaint.alpha = 8 + i * 7
            ringPaint.strokeWidth = density * (.55f + .057f * i)
            canvas.drawArc(arcRect, angle - direction * (36 - i) * 3f, direction * 3.2f, false, ringPaint)
        }
        val rad = Math.toRadians(angle.toDouble())
        val px = x + rx * cos(rad).toFloat()
        val py = y + ry * sin(rad).toFloat()
        glow(canvas, px, py, density * 16, 255)
        fillPaint.color = color
        canvas.drawCircle(px, py, density * 3.6f, fillPaint)
        fillPaint.color = Color.WHITE
        canvas.drawCircle(px, py, density * 2.2f, fillPaint)
        drawStar(canvas, px, py, density * 7, density, 4, fillPaint)
    }

    private fun drawStar(canvas: Canvas, cx: Float, cy: Float, outerR: Float, innerR: Float, points: Int, paint: Paint) {
        starPath.reset()
        val total = points * 2
        for (i in 0 until total) {
            val angle = Math.toRadians((-90.0 + i * 360.0 / total))
            val r = if (i % 2 == 0) outerR else innerR
            val x = cx + (cos(angle) * r).toFloat()
            val y = cy + (sin(angle) * r).toFloat()
            if (i == 0) starPath.moveTo(x, y) else starPath.lineTo(x, y)
        }
        starPath.close()
        canvas.drawPath(starPath, paint)
    }

    private fun drawNode(canvas: Canvas, cx: Float, cy: Float, radius: Float, deg: Float, dotR: Float, color: Int) {
        val rad = Math.toRadians(deg.toDouble())
        val x = cx + (cos(rad) * radius).toFloat()
        val y = cy + (sin(rad) * radius).toFloat()
        glowPaint.color = Color.argb(72, Color.red(color), Color.green(color), Color.blue(color))
        canvas.drawCircle(x, y, dotR * 2.1f, glowPaint)
        fillPaint.color = color
        canvas.drawCircle(x, y, dotR, fillPaint)
    }
}
