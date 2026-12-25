package com.winkvpn.android

import android.content.Context
import android.graphics.Canvas
import android.widget.LinearLayout
import dev.liquidglass.core.GlassBackdropLayout
import dev.liquidglass.core.GlassDrawParams
import dev.liquidglass.core.GlassRenderer

// Keep the controllers' vertical child layout and visibility handling intact.
internal class LiquidPanel(context: Context) : LinearLayout(context) {
    private val renderer = GlassRenderer()

    init {
        orientation = VERTICAL
        setWillNotDraw(false)
    }

    override fun onDraw(canvas: Canvas) {
        val w = width.toFloat()
        val h = height.toFloat()
        val density = resources.displayMetrics.density
        val backdrop = GlassBackdropLayout.findNearest(this)
        renderer.drawLens(
            canvas,
            GlassDrawParams(w, h, w / 2, h / 2, w / 2, h / 2,
                cornerRadius = 26f * density, density = density),
            backdrop?.getBackdropPairFor(this, forceRefresh = false)
        )
    }
}
