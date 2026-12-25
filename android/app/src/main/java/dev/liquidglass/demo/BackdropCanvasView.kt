package dev.liquidglass.demo

import android.content.Context
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.RadialGradient
import android.graphics.Shader
import android.view.View
import dev.liquidglass.core.GlassConfig
import dev.liquidglass.core.dp
import dev.liquidglass.core.withAlpha
import kotlin.math.hypot

enum class DemoBackdropStyle {
    GRID,
    AURORA
}

/**
 * Matches `liquidglass.onemorethink.dev`'s signature clean neutral backdrop:
 * - [DemoBackdropStyle.GRID]: Pure light `#FFFFFF` / dark `#0B0B0E` with the exact subtle fine
 *   40dp grid fading smoothly toward the edges so glass refraction shows without visual noise.
 * - [DemoBackdropStyle.AURORA]: Optional soft ambient color orbs to inspect chromatic tint spill.
 *
 * Caches the rendered result into a single [Bitmap] keyed by `(width, height, style, isDark)` so
 * both on-screen frames and software backdrop captures are a single fast blit.
 */
class BackdropCanvasView(context: Context) : View(context) {

    var style: DemoBackdropStyle = DemoBackdropStyle.GRID
        set(value) {
            if (field != value) {
                field = value
                cachedStyle = null
                invalidate()
            }
        }

    private val bgPaint = Paint()
    private val linePaint = Paint(Paint.ANTI_ALIAS_FLAG)
    private val orbPaint = Paint(Paint.ANTI_ALIAS_FLAG)

    private var cachedBmp: Bitmap? = null
    private var cachedW = 0
    private var cachedH = 0
    private var cachedStyle: DemoBackdropStyle? = null
    private var cachedDark = false

    override fun onDetachedFromWindow() {
        cachedBmp = null
        cachedStyle = null
        super.onDetachedFromWindow()
    }

    override fun onDraw(canvas: Canvas) {
        val w = width
        val h = height
        if (w <= 0 || h <= 0) return
        val isDark = GlassConfig.isDark
        val existing = cachedBmp
        if (existing == null || cachedW != w || cachedH != h || cachedStyle != style || cachedDark != isDark) {
            val bmp = if (existing != null && cachedW == w && cachedH == h) {
                existing
            } else {
                Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888).also { cachedBmp = it }
            }
            val off = Canvas(bmp)
            renderBackdrop(off, w.toFloat(), h.toFloat(), isDark)
            cachedW = w
            cachedH = h
            cachedStyle = style
            cachedDark = isDark
        }
        cachedBmp?.let { canvas.drawBitmap(it, 0f, 0f, null) }
    }

    private fun renderBackdrop(canvas: Canvas, w: Float, h: Float, isDark: Boolean) {
        bgPaint.color = GlassConfig.palette.surface
        canvas.drawRect(0f, 0f, w, h, bgPaint)

        if (style == DemoBackdropStyle.AURORA) {
            drawOrb(canvas, w * 0.16f, h * 0.18f, maxOf(w, h) * 0.42f, if (isDark) Color.parseColor("#2563EB") else Color.parseColor("#93C5FD"), if (isDark) 0.28f else 0.30f)
            drawOrb(canvas, w * 0.86f, h * 0.26f, maxOf(w, h) * 0.36f, if (isDark) Color.parseColor("#7C3AED") else Color.parseColor("#DDD6FE"), if (isDark) 0.26f else 0.34f)
            drawOrb(canvas, w * 0.22f, h * 0.72f, maxOf(w, h) * 0.34f, if (isDark) Color.parseColor("#0891B2") else Color.parseColor("#99F6E4"), if (isDark) 0.22f else 0.28f)
            drawOrb(canvas, w * 0.82f, h * 0.78f, maxOf(w, h) * 0.38f, if (isDark) Color.parseColor("#EA580C") else Color.parseColor("#FED7AA"), if (isDark) 0.18f else 0.24f)
        }

        // Signature fine architectural grid (40dp cells, soft edge fade)
        val cell = dp(40f)
        val baseLineColor = if (isDark) Color.WHITE else Color.BLACK
        val maxAlpha = if (style == DemoBackdropStyle.GRID) (if (isDark) 0.10f else 0.085f) else (if (isDark) 0.055f else 0.045f)
        linePaint.strokeWidth = dp(0.75f).coerceAtLeast(1f)

        val cx = w * 0.5f
        val cy = h * 0.45f
        val rx = maxOf(w * 0.55f, 1f)
        val ry = maxOf(h * 0.55f, 1f)

        val cols = (w / cell).toInt() + 1
        val rows = (h / cell).toInt() + 1
        for (c in 0..cols) {
            val x = c * cell
            for (r in 0..rows) {
                val y = r * cell
                val dist = hypot((x - cx) / rx, (y - cy) / ry)
                val fade = ((1f - dist) / 0.55f).coerceIn(0f, 1f)
                if (fade <= 0.02f) continue
                linePaint.color = withAlpha(baseLineColor, maxAlpha * fade)
                canvas.drawLine(x, y, (x + cell).coerceAtMost(w), y, linePaint)
                canvas.drawLine(x, y, x, (y + cell).coerceAtMost(h), linePaint)
            }
        }
    }

    private fun drawOrb(canvas: Canvas, cx: Float, cy: Float, r: Float, color: Int, alpha: Float) {
        orbPaint.shader = RadialGradient(
            cx, cy, r.coerceAtLeast(1f),
            intArrayOf(withAlpha(color, alpha), withAlpha(color, alpha * 0.35f), Color.TRANSPARENT),
            floatArrayOf(0f, 0.45f, 1f),
            Shader.TileMode.CLAMP
        )
        canvas.drawCircle(cx, cy, r, orbPaint)
    }
}
