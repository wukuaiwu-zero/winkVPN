package com.winkvpn.android

import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.LinearGradient
import android.graphics.Paint
import android.graphics.Path
import android.graphics.Shader
import android.view.View

internal class PulseWaveformView(context: Context) : View(context) {

    private val maxSamples = 20
    private val samples = FloatArray(maxSamples) { 0.14f }
    private var active = false

    private val density = context.resources.displayMetrics.density
    private val linePath = Path()
    private val areaPath = Path()

    private val gridPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeWidth = 1f * density
    }
    private val areaPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.FILL
    }
    private val linePaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeWidth = 2.1f * density
        strokeCap = Paint.Cap.ROUND
        strokeJoin = Paint.Join.ROUND
    }
    private val dotPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.FILL
    }
    private val glowPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.FILL
    }

    fun pushSample(normValue: Float, isActive: Boolean) {
        active = isActive
        val clamped = normValue.coerceIn(0.12f, 0.94f)
        for (i in 0 until maxSamples - 1) {
            samples[i] = samples[i + 1]
        }
        samples[maxSamples - 1] = clamped
        invalidate()
    }

    override fun onDraw(canvas: Canvas) {
        super.onDraw(canvas)
        val w = width.toFloat()
        val h = height.toFloat()
        if (w <= 10f || h <= 10f) return

        val strokeA = Color.parseColor(if (active) P.ORB_RING_B else P.ORB_RING_A)
        val strokeB = Color.parseColor(P.ORB_RING_A)

        // Subtle horizontal guide lines
        gridPaint.color = Color.parseColor(P.WAVE_GRID)
        canvas.drawLine(0f, h * 0.34f, w, h * 0.34f, gridPaint)
        canvas.drawLine(0f, h * 0.67f, w, h * 0.67f, gridPaint)

        val topPad = 6f * density
        val botPad = 5f * density
        val usable = h - topPad - botPad
        val stepX = (w - 8f * density) / (maxSamples - 1)

        linePath.reset()
        areaPath.reset()

        var lastX = 0f
        var lastY = h - botPad - samples[0] * usable
        linePath.moveTo(0f, lastY)
        areaPath.moveTo(0f, h)
        areaPath.lineTo(0f, lastY)

        for (i in 1 until maxSamples) {
            val x = i * stepX
            val y = h - botPad - samples[i] * usable
            val cx = (lastX + x) / 2f
            linePath.cubicTo(cx, lastY, cx, y, x, y)
            areaPath.cubicTo(cx, lastY, cx, y, x, y)
            lastX = x
            lastY = y
        }
        areaPath.lineTo(lastX, h)
        areaPath.close()

        areaPaint.shader = LinearGradient(
            0f,
            0f,
            0f,
            h,
            Color.argb(if (active) 76 else 36, Color.red(strokeA), Color.green(strokeA), Color.blue(strokeA)),
            Color.TRANSPARENT,
            Shader.TileMode.CLAMP
        )
        canvas.drawPath(areaPath, areaPaint)

        linePaint.shader = LinearGradient(
            0f,
            0f,
            w,
            0f,
            strokeB,
            strokeA,
            Shader.TileMode.CLAMP
        )
        canvas.drawPath(linePath, linePaint)

        glowPaint.color = Color.argb(85, Color.red(strokeA), Color.green(strokeA), Color.blue(strokeA))
        canvas.drawCircle(lastX, lastY, 6f * density, glowPaint)
        dotPaint.color = strokeA
        canvas.drawCircle(lastX, lastY, 2.8f * density, dotPaint)
    }
}
