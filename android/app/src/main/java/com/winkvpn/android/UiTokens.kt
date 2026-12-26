package com.winkvpn.android

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.res.ColorStateList
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Path
import android.graphics.RectF
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.net.ConnectivityManager
import android.net.LinkProperties
import android.view.HapticFeedbackConstants
import android.view.View
import android.view.ViewGroup
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.Toast
import java.net.Inet4Address
import kotlin.math.cos
import kotlin.math.sin

internal object P {
    val IS_DARK: Boolean get() = ThemeStore.palette.isDark
    val IS_CABIN_DARK: Boolean get() = ThemeStore.palette.isCabinDark
    val BG: String get() = ThemeStore.palette.bg
    val SURFACE: String get() = ThemeStore.palette.surface
    val SURFACE_HOVER: String get() = ThemeStore.palette.surfaceHover
    val WELL: String get() = ThemeStore.palette.well
    val TRACK: String get() = ThemeStore.palette.track
    val BORDER: String get() = ThemeStore.palette.border

    val CABIN: String get() = ThemeStore.palette.cabin
    val CABIN_WELL: String get() = ThemeStore.palette.cabinWell
    val CABIN_BORDER: String get() = ThemeStore.palette.cabinBorder
    val CABIN_TEXT: String get() = ThemeStore.palette.cabinText
    val CABIN_MUTED: String get() = ThemeStore.palette.cabinMuted
    val CABIN_CHIP_BG: String get() = ThemeStore.palette.cabinChipBg
    val CABIN_CHIP_TEXT: String get() = ThemeStore.palette.cabinChipText

    val TEXT: String get() = ThemeStore.palette.text
    val TEXT_SEC: String get() = ThemeStore.palette.textSec
    val MUTED: String get() = ThemeStore.palette.muted

    val INDIGO: String get() = ThemeStore.palette.indigo
    val CYAN: String get() = ThemeStore.palette.cyan
    val CYAN_BRIGHT: String get() = ThemeStore.palette.cyanBright
    val CYAN_SOFT: String get() = ThemeStore.palette.cyanSoft
    val CYAN_INK: String get() = ThemeStore.palette.cyanInk
    val ON_CYAN: String get() = ThemeStore.palette.onCyan

    val CORAL: String get() = ThemeStore.palette.coral
    val CORAL_SOFT: String get() = ThemeStore.palette.coralSoft
    val CORAL_INK: String get() = ThemeStore.palette.coralInk

    val MINT: String get() = ThemeStore.palette.mint
    val MINT_SOLID: String get() = ThemeStore.palette.mintSolid
    val MINT_INK: String get() = ThemeStore.palette.mintInk
    val MINT_SOFT: String get() = ThemeStore.palette.mintSoft
    val AMBER: String get() = ThemeStore.palette.amber
    val WARN_INK: String get() = ThemeStore.palette.warnInk

    val RIPPLE: String get() = ThemeStore.palette.ripple
    val RAIL_LEFT: String get() = ThemeStore.palette.railLeft
    val RAIL_RIGHT: String get() = ThemeStore.palette.railRight
    val ORB_RING_A: String get() = ThemeStore.palette.orbRingA
    val ORB_RING_B: String get() = ThemeStore.palette.orbRingB
    val ORB_GOLD: String get() = ThemeStore.palette.orbGold
    val ORB_TRACK: String get() = ThemeStore.palette.orbTrack
    val ORB_CORE_FILL: String get() = ThemeStore.palette.orbCoreFill
    val ORB_ACTIVE: String get() = ThemeStore.palette.orbActiveColor
    val SOLID_BTN_BG: String get() = ThemeStore.palette.solidBtnBg
    val SOLID_BTN_TEXT: String get() = ThemeStore.palette.solidBtnText
    val BOOST_ON_BG: String get() = ThemeStore.palette.boostOnBg
    val BOOST_ON_TEXT: String get() = ThemeStore.palette.boostOnText
    val NAT_GOOD: String get() = ThemeStore.palette.natGood
    val NAT_GOOD_BG: String get() = ThemeStore.palette.natGoodBg
    val NAT_WARN: String get() = ThemeStore.palette.natWarn
    val NAT_BAD: String get() = ThemeStore.palette.natBad
    val WAVE_GRID: String get() = ThemeStore.palette.waveGrid
    val BADGE_BG: String get() = ThemeStore.palette.badgeBg
    val BADGE_TEXT: String get() = ThemeStore.palette.badgeText
    val DIVIDER: String get() = ThemeStore.palette.dividerHex
}

internal class WinkLogoView(context: Context) : View(context) {
    private val paint = Paint(Paint.ANTI_ALIAS_FLAG)
    private val rect = RectF()
    private val winkRect = RectF()
    private val starPath = Path()

    override fun onDraw(canvas: Canvas) {
        super.onDraw(canvas)
        val s = minOf(width, height) / 32f
        canvas.save()
        canvas.scale(s, s)

        when (ThemeStore.currentTheme) {
            AppTheme.GLASS -> {
                // Liquid Glass Orbital W emblem matching app launcher icon
                paint.style = Paint.Style.FILL
                paint.color = Color.parseColor("#2B7CE8FF")
                canvas.drawCircle(16f, 16f, 10.6f, paint)

                paint.style = Paint.Style.STROKE
                paint.strokeCap = Paint.Cap.ROUND
                paint.strokeJoin = Paint.Join.ROUND
                paint.strokeWidth = 1.45f
                paint.color = Color.parseColor("#88EFFF")
                canvas.drawCircle(16f, 16f, 10.6f, paint)

                // Tilted glass orbital ring
                canvas.save()
                canvas.rotate(-22f, 16f, 16f)
                rect.set(2.2f, 10.8f, 29.8f, 21.2f)
                paint.strokeWidth = 1.75f
                paint.color = Color.parseColor("#A78BFA")
                canvas.drawArc(rect, -25f, 185f, false, paint)
                paint.color = Color.parseColor("#6CEBFF")
                canvas.drawArc(rect, 155f, 95f, false, paint)
                canvas.restore()

                // Crisp frosted white "W" + ice-cyan spark dot
                starPath.reset()
                starPath.moveTo(10.2f, 12.6f)
                starPath.lineTo(13.0f, 20.0f)
                starPath.lineTo(16.0f, 14.3f)
                starPath.lineTo(19.0f, 20.0f)
                starPath.lineTo(21.8f, 12.6f)
                paint.strokeWidth = 2.35f
                paint.color = Color.WHITE
                canvas.drawPath(starPath, paint)

                paint.style = Paint.Style.FILL
                paint.color = Color.parseColor("#7CF0FF")
                canvas.drawCircle(23.2f, 11.2f, 1.55f, paint)
            }
            AppTheme.QUANTUM -> {
                // Quantum Orbital emblem
                paint.style = Paint.Style.STROKE
                paint.strokeCap = Paint.Cap.ROUND
                paint.strokeWidth = 2.0f
                paint.color = Color.parseColor("#6366F1")
                rect.set(4.5f, 4.5f, 27.5f, 27.5f)
                canvas.drawArc(rect, 20f, 210f, false, paint)

                paint.strokeWidth = 1.9f
                paint.color = Color.parseColor("#00D2FF")
                canvas.drawCircle(16f, 16f, 7.5f, paint)

                paint.style = Paint.Style.FILL
                paint.color = Color.parseColor("#00D2FF")
                canvas.drawCircle(16f, 16f, 3.2f, paint)
                paint.color = Color.parseColor("#F59E0B")
                canvas.drawCircle(24.5f, 9.5f, 2.0f, paint)
            }
            AppTheme.SILVER -> {
                // Light Silver Cobalt Fluid Ring emblem
                paint.style = Paint.Style.STROKE
                paint.strokeCap = Paint.Cap.ROUND
                paint.strokeWidth = 2.0f
                paint.color = Color.parseColor("#DCE3EE")
                canvas.drawCircle(16f, 16f, 11.5f, paint)

                rect.set(4.5f, 4.5f, 27.5f, 27.5f)
                paint.strokeWidth = 2.6f
                paint.color = Color.parseColor("#0066FF")
                canvas.drawArc(rect, -90f, 95f, false, paint)
                paint.strokeWidth = 2.3f
                paint.color = Color.parseColor("#00B4D8")
                canvas.drawArc(rect, 10f, 110f, false, paint)

                paint.strokeWidth = 1.5f
                paint.color = Color.parseColor("#590066FF")
                canvas.drawCircle(16f, 16f, 6.8f, paint)

                paint.style = Paint.Style.FILL
                paint.color = Color.parseColor("#0066FF")
                canvas.drawCircle(16f, 16f, 3.4f, paint)
            }
            AppTheme.SWITCH -> {
                // Classic Switch Joy-Con Wink emblem
                paint.style = Paint.Style.FILL
                paint.color = Color.parseColor("#00C3E3")
                rect.set(4f, 4.5f, 14.5f, 27.5f)
                canvas.drawRoundRect(rect, 5.2f, 5.2f, paint)
                paint.color = Color.WHITE
                canvas.drawCircle(9.25f, 12f, 2.15f, paint)
                canvas.drawCircle(9.25f, 19f, 1.25f, paint)

                paint.color = Color.parseColor("#FF4554")
                rect.set(17.5f, 4.5f, 28f, 27.5f)
                canvas.drawRoundRect(rect, 5.2f, 5.2f, paint)

                paint.color = Color.WHITE
                paint.style = Paint.Style.STROKE
                paint.strokeWidth = 2.1f
                paint.strokeCap = Paint.Cap.ROUND
                winkRect.set(20.1f, 10.6f, 25.0f, 15.2f)
                canvas.drawArc(winkRect, 200f, 140f, false, paint)

                paint.style = Paint.Style.FILL
                canvas.drawCircle(22.75f, 19.5f, 2.0f, paint)
            }
            AppTheme.KIRBY -> {
                // Kirby Warp Star emblem
                paint.style = Paint.Style.STROKE
                paint.strokeCap = Paint.Cap.ROUND
                paint.strokeWidth = 1.9f
                paint.color = Color.parseColor("#FFB7D5")
                rect.set(4.6f, 4.6f, 27.4f, 27.4f)
                canvas.drawArc(rect, -30f, 140f, false, paint)
                canvas.drawArc(rect, 150f, 140f, false, paint)

                starPath.reset()
                for (i in 0 until 10) {
                    val angle = Math.toRadians((-90 + i * 36).toDouble())
                    val r = if (i % 2 == 0) 8.6f else 3.8f
                    val sx = 16f + (cos(angle) * r).toFloat()
                    val sy = 16f + (sin(angle) * r).toFloat()
                    if (i == 0) starPath.moveTo(sx, sy) else starPath.lineTo(sx, sy)
                }
                starPath.close()
                paint.style = Paint.Style.FILL
                paint.color = Color.parseColor("#FFE066")
                canvas.drawPath(starPath, paint)
                paint.style = Paint.Style.STROKE
                paint.strokeWidth = 0.85f
                paint.strokeJoin = Paint.Join.ROUND
                paint.color = Color.parseColor("#FFB7D5")
                canvas.drawPath(starPath, paint)

                paint.style = Paint.Style.FILL
                paint.color = Color.parseColor("#4DA6FF")
                canvas.drawCircle(25.5f, 8.5f, 1.8f, paint)
                paint.color = Color.parseColor("#FFF9FA")
                canvas.drawCircle(6.8f, 22.2f, 1.4f, paint)
            }
        }
        canvas.restore()
    }
}

internal fun View.hapticTap() {
    performHapticFeedback(HapticFeedbackConstants.KEYBOARD_TAP)
}

internal fun Context.dp(v: Int): Int = (v * resources.displayMetrics.density).toInt()

internal fun Context.toast(msg: String) {
    Toast.makeText(this, msg, Toast.LENGTH_SHORT).show()
}

internal fun Context.roundedSurface(
    fillHex: String,
    strokeHex: String?,
    radiusDp: Float,
    strokeDp: Int
): GradientDrawable {
    return GradientDrawable().apply {
        shape = GradientDrawable.RECTANGLE
        cornerRadius = radiusDp * resources.displayMetrics.density
        setColor(Color.parseColor(fillHex))
        if (strokeHex != null && strokeDp > 0) {
            setStroke(dp(strokeDp), Color.parseColor(strokeHex))
        }
    }
}

internal fun Context.rippleSurface(
    fillHex: String,
    strokeHex: String?,
    rippleHex: String,
    radiusDp: Float
): RippleDrawable {
    val content = roundedSurface(fillHex, strokeHex, radiusDp, if (strokeHex != null) 1 else 0)
    val mask = roundedSurface("#FFFFFF", null, radiusDp, 0)
    return RippleDrawable(ColorStateList.valueOf(Color.parseColor(rippleHex)), content, mask)
}

internal fun Context.makeObsidianDeck(): LinearLayout {
    if (ThemeStore.currentTheme == AppTheme.GLASS) {
        return liquidPanel().apply {
            setPadding(context.dp(16), context.dp(15), context.dp(16), context.dp(15))
        }
    }
    val ctx = this
    return LinearLayout(ctx).apply {
        orientation = LinearLayout.VERTICAL
        val showBorder = P.IS_DARK || !P.IS_CABIN_DARK
        background = ctx.roundedSurface(P.CABIN, if (showBorder) P.CABIN_BORDER else null, 22f, if (showBorder) 1 else 0)
        elevation = ctx.dp(if (P.IS_CABIN_DARK && !P.IS_DARK) 4 else 2).toFloat()
        setPadding(ctx.dp(16), ctx.dp(11), ctx.dp(16), ctx.dp(15))

        // Signature Twin-Color Accent Rail
        val rail = LinearLayout(ctx).apply {
            orientation = LinearLayout.HORIZONTAL
        }
        val left = View(ctx).apply { background = ctx.roundedSurface(P.RAIL_LEFT, null, 999f, 0) }
        val right = View(ctx).apply { background = ctx.roundedSurface(P.RAIL_RIGHT, null, 999f, 0) }
        rail.addView(left, LinearLayout.LayoutParams(0, ctx.dp(3), 1f).apply { rightMargin = ctx.dp(6) })
        rail.addView(right, LinearLayout.LayoutParams(0, ctx.dp(3), 1f))
        addView(rail, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ctx.dp(3)).apply {
            bottomMargin = ctx.dp(12)
        })
    }
}

internal fun Context.makeWhiteCard(): LinearLayout {
    if (ThemeStore.currentTheme == AppTheme.GLASS) {
        return liquidPanel().apply {
            setPadding(context.dp(15), context.dp(14), context.dp(15), context.dp(14))
        }
    }
    val ctx = this
    return LinearLayout(ctx).apply {
        orientation = LinearLayout.VERTICAL
        background = ctx.roundedSurface(P.SURFACE, P.BORDER, 20f, 1)
        elevation = ctx.dp(1).toFloat()
        setPadding(ctx.dp(15), ctx.dp(14), ctx.dp(15), ctx.dp(14))
    }
}

internal fun Context.makeTabButton(label: String, onClick: () -> Unit): Button {
    val ctx = this
    return Button(ctx).apply {
        text = label
        textSize = 13f
        typeface = Typeface.DEFAULT_BOLD
        isAllCaps = false
        minHeight = 0
        minimumHeight = 0
        setPadding(ctx.dp(8), ctx.dp(9), ctx.dp(8), ctx.dp(9))
        stateListAnimator = null
        setOnClickListener {
            hapticTap()
            onClick()
        }
    }
}

internal fun Context.styleTabButton(btn: Button, active: Boolean) {
    if (active) {
        btn.setTextColor(Color.parseColor(P.TEXT))
        btn.background = roundedSurface(
            if (P.IS_DARK) (if (ThemeStore.currentTheme == AppTheme.KIRBY) "#2E2448" else "#1E2640") else P.SURFACE,
            if (P.IS_DARK) P.CABIN_BORDER else null,
            999f,
            if (P.IS_DARK) 1 else 0
        )
        btn.elevation = dp(2).toFloat()
    } else {
        btn.setTextColor(Color.parseColor(P.TEXT_SEC))
        btn.background = null
        btn.elevation = 0f
    }
}

internal fun Context.makeSolidButton(
    label: String,
    fillHex: String,
    textHex: String,
    heightDp: Int,
    onClick: () -> Unit
): Button {
    val ctx = this
    return Button(ctx).apply {
        text = label
        textSize = 13.5f
        typeface = Typeface.DEFAULT_BOLD
        isAllCaps = false
        minHeight = 0
        minimumHeight = 0
        setTextColor(Color.parseColor(textHex))
        background = ctx.rippleSurface(fillHex, null, "#28FFFFFF", 16f)
        stateListAnimator = null
        setOnClickListener {
            hapticTap()
            onClick()
        }
    }
}

internal fun Context.makePillBtn(
    label: String,
    fillHex: String,
    textHex: String,
    onClick: () -> Unit
): Button {
    val ctx = this
    return Button(ctx).apply {
        text = label
        textSize = 11f
        typeface = Typeface.DEFAULT_BOLD
        isAllCaps = false
        minHeight = 0
        minimumHeight = 0
        minWidth = 0
        minimumWidth = 0
        setPadding(ctx.dp(10), ctx.dp(5), ctx.dp(10), ctx.dp(5))
        setTextColor(Color.parseColor(textHex))
        background = ctx.rippleSurface(fillHex, null, "#20FFFFFF", 999f)
        stateListAnimator = null
        setOnClickListener {
            hapticTap()
            onClick()
        }
    }
}

internal fun Context.styleFilterPill(btn: Button, active: Boolean) {
    btn.setTextColor(Color.parseColor(if (active) P.CYAN_INK else P.TEXT_SEC))
    btn.background = rippleSurface(if (active) P.CYAN_SOFT else P.WELL, if (active && P.IS_DARK) P.CYAN else null, P.RIPPLE, 999f)
}

internal fun Context.makeEditText(hintStr: String): EditText {
    val ctx = this
    return EditText(ctx).apply {
        hint = hintStr
        textSize = 13f
        isSingleLine = true
        setTextColor(Color.parseColor(P.TEXT))
        setHintTextColor(Color.parseColor(P.MUTED))
        background = ctx.roundedSurface(P.WELL, if (P.IS_DARK) P.BORDER else null, 12f, if (P.IS_DARK) 1 else 0)
        setPadding(ctx.dp(13), ctx.dp(10), ctx.dp(13), ctx.dp(10))
    }
}

internal fun Context.detectWifiIpv4(): String? {
    return runCatching {
        val cm = getSystemService(Context.CONNECTIVITY_SERVICE) as ConnectivityManager
        val lp: LinkProperties? = cm.getLinkProperties(cm.activeNetwork)
        lp?.linkAddresses
            ?.map { it.address }
            ?.firstOrNull { it is Inet4Address && !it.isLoopbackAddress }
            ?.hostAddress
    }.getOrNull()
}

internal fun Context.copyToClipboard(label: String, value: String) {
    val cm = getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
    cm.setPrimaryClip(ClipData.newPlainText(label, value))
    toast("已复制：$value")
}

internal fun regionCode(region: String): String {
    return when (region.trim()) {
        "日本" -> "JP"
        "香港" -> "HK"
        "台湾" -> "TW"
        "新加坡" -> "SG"
        "韩国" -> "KR"
        "美国" -> "US"
        "英国" -> "UK"
        "德国" -> "DE"
        "法国" -> "FR"
        "加拿大" -> "CA"
        "澳洲", "澳大利亚" -> "AU"
        "" -> "GL"
        else -> region.trim().take(2).uppercase()
    }
}

internal fun formatSpeed(bps: Long): String {
    if (bps <= 0L) return "0 B/s"
    if (bps < 1024L) return "$bps B/s"
    if (bps < 1024L * 1024L) return String.format("%.1f KB/s", bps / 1024.0)
    return String.format("%.2f MB/s", bps / (1024.0 * 1024.0))
}
