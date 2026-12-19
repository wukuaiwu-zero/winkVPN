package com.winkvpn.android

import android.animation.ValueAnimator
import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Path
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
    private val subPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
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

    override fun onAttachedToWindow() {
        super.onAttachedToWindow()
        startSpin()
    }

    override fun onDetachedFromWindow() {
        stopSpin()
        surgeAnimator?.cancel()
        surgeAnimator = null
        super.onDetachedFromWindow()
    }

    override fun onVisibilityChanged(changedView: View, visibility: Int) {
        super.onVisibilityChanged(changedView, visibility)
        if (visibility == VISIBLE && isAttachedToWindow) {
            startSpin()
        } else {
            stopSpin()
        }
    }

    private fun startSpin() {
        if (spinAnimator?.isRunning == true) return
        spinAnimator = ValueAnimator.ofFloat(0f, 360f).apply {
            duration = 14000L
            repeatCount = ValueAnimator.INFINITE
            interpolator = LinearInterpolator()
            addUpdateListener { anim ->
                spinDeg = anim.animatedValue as Float
                invalidate()
            }
            start()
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
