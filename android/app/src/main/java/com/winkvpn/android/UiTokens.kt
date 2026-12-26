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
    private val starPath = Path()

    override fun onDraw(canvas: Canvas) {
        super.onDraw(canvas)
        val s = minOf(width, height) / 32f
        val dark = P.IS_DARK
        canvas.save()
        canvas.scale(s, s)

        // Liquid Glass Orbital W emblem (adapts crisply to Dark & Light glass modes)
        paint.style = Paint.Style.FILL
        paint.color = Color.parseColor(if (dark) "#2B7CE8FF" else "#260284C7")
        canvas.drawCircle(16f, 16f, 10.6f, paint)

        paint.style = Paint.Style.STROKE
        paint.strokeCap = Paint.Cap.ROUND
        paint.strokeJoin = Paint.Join.ROUND
        paint.strokeWidth = 1.45f
        paint.color = Color.parseColor(if (dark) "#88EFFF" else "#0284C7")
        canvas.drawCircle(16f, 16f, 10.6f, paint)

        // Tilted glass orbital ring
        canvas.save()
        canvas.rotate(-22f, 16f, 16f)
        rect.set(2.2f, 10.8f, 29.8f, 21.2f)
        paint.strokeWidth = 1.75f
        paint.color = Color.parseColor(if (dark) "#A78BFA" else "#7C3AED")
        canvas.drawArc(rect, -25f, 185f, false, paint)
        paint.color = Color.parseColor(if (dark) "#6CEBFF" else "#0EA5E9")
        canvas.drawArc(rect, 155f, 95f, false, paint)
        canvas.restore()

        // Crisp "W" + spark dot
        starPath.reset()
        starPath.moveTo(10.2f, 12.6f)
        starPath.lineTo(13.0f, 20.0f)
        starPath.lineTo(16.0f, 14.3f)
        starPath.lineTo(19.0f, 20.0f)
        starPath.lineTo(21.8f, 12.6f)
        paint.strokeWidth = 2.35f
        paint.color = if (dark) Color.WHITE else Color.parseColor("#0F172A")
        canvas.drawPath(starPath, paint)

        paint.style = Paint.Style.FILL
        paint.color = Color.parseColor(if (dark) "#7CF0FF" else "#0284C7")
        canvas.drawCircle(23.2f, 11.2f, 1.55f, paint)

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
    return liquidPanel().apply {
        setPadding(context.dp(16), context.dp(15), context.dp(16), context.dp(15))
    }
}

internal fun Context.makeWhiteCard(): LinearLayout {
    return liquidPanel().apply {
        setPadding(context.dp(15), context.dp(14), context.dp(15), context.dp(14))
    }
}

internal fun Context.makeSolidButton(
    label: String,
    fillHex: String,
    textHex: String,
    @Suppress("UNUSED_PARAMETER") heightDp: Int,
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
    btn.background = rippleSurface(if (active) P.CYAN_SOFT else P.WELL, if (active) P.CYAN else P.BORDER, P.RIPPLE, 999f)
}

internal fun Context.makeEditText(hintStr: String): EditText {
    val ctx = this
    return EditText(ctx).apply {
        hint = hintStr
        textSize = 13f
        isSingleLine = true
        setTextColor(Color.parseColor(P.TEXT))
        setHintTextColor(Color.parseColor(P.MUTED))
        background = ctx.roundedSurface(P.WELL, P.BORDER, 12f, 1)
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
