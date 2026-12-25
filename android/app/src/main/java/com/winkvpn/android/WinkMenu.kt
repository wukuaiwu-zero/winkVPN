package com.winkvpn.android

import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.view.Gravity
import android.view.View
import android.view.ViewGroup.LayoutParams.WRAP_CONTENT
import android.widget.LinearLayout
import dev.liquidglass.components.GlassPopupOverlay
import dev.liquidglass.components.GlassPopupOpening
import android.widget.ScrollView
import android.widget.TextView
import dev.liquidglass.core.GlassIconType
import dev.liquidglass.core.GlassIcons

internal fun Context.showWinkMenu(anchor: View, proxy: ProxyTabController?, select: (AppTheme) -> Unit) {
    val ctx = this
    val panel = LinearLayout(ctx).apply {
        orientation = LinearLayout.VERTICAL
        setPadding(dp(7), dp(7), dp(7), dp(7))
    }
    lateinit var popup: GlassPopupOverlay
    fun open() {
        val width = minOf(dp(236), anchor.rootView.width - dp(32))
        panel.measure(View.MeasureSpec.makeMeasureSpec(width, View.MeasureSpec.EXACTLY), View.MeasureSpec.UNSPECIFIED)
        val height = minOf(panel.measuredHeight, anchor.rootView.height - dp(110))
        (panel.parent as? ScrollView)?.removeView(panel)
        popup = GlassPopupOverlay(ctx, anchor, GlassPopupOpening.STRETCH, width, height,
            ScrollView(ctx).apply { addView(panel) })
        popup.show()
    }

    fun row(label: String, icon: GlassIconType, suffix: String = "", selected: Boolean = false, action: () -> Unit) {
        val item = LinearLayout(ctx).apply {
            gravity = Gravity.CENTER_VERTICAL
            minimumHeight = dp(50)
            setPadding(dp(12), dp(6), dp(12), dp(6))
            background = rippleSurface(if (selected) P.CYAN_SOFT else "#00000000", null, P.RIPPLE, 17f)
            setOnClickListener { it.hapticTap(); action() }
        }
        item.addView(object : View(ctx) {
            override fun onDraw(canvas: Canvas) {
                GlassIcons.draw(canvas, icon, width / 2f, height / 2f, width.toFloat(),
                    Color.parseColor(P.CYAN_INK), dp(2).toFloat())
            }
        }, LinearLayout.LayoutParams(dp(21), dp(21)))
        item.addView(TextView(ctx).apply {
            text = label
            textSize = 14f
            setTextColor(Color.parseColor(if (selected) P.CYAN_INK else P.TEXT))
        }, LinearLayout.LayoutParams(0, WRAP_CONTENT, 1f).apply { marginStart = dp(11) })
        if (suffix.isNotEmpty()) item.addView(TextView(ctx).apply {
            text = suffix
            textSize = 12f
            setTextColor(Color.parseColor(P.TEXT_SEC))
        })
        panel.addView(item)
    }

    fun divider() {
        panel.addView(View(ctx).apply { setBackgroundColor(Color.parseColor(P.BORDER)) },
            LinearLayout.LayoutParams(-1, dp(1)).apply { setMargins(dp(12), dp(3), dp(12), dp(3)) })
    }

    if (proxy != null) {
        row("管理订阅", GlassIconType.LAYERS) {
            popup.dismiss()
            proxy.showSubscription()
        }
        row("Switch 填写指南", GlassIconType.INFO) {
            popup.dismiss()
            proxy.showProxyGuideDialog()
        }
        divider()
    }
    row("外观主题", GlassIconType.SPARKLE, ThemeStore.currentTheme.label + "  ›") {
        panel.removeAllViews()
        for (theme in AppTheme.values()) {
            val selected = theme == ThemeStore.currentTheme
            row(theme.label, if (selected) GlassIconType.CHECK else GlassIconType.SPARKLE, selected = selected) {
                popup.dismiss()
                select(theme)
            }
        }
        popup.dismissImmediate()
        open()
    }
    open()
}
