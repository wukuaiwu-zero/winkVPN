package com.winkvpn.android

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.res.ColorStateList
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.RectF
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.net.ConnectivityManager
import android.net.LinkProperties
import android.view.View
import android.view.ViewGroup
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.Toast
import java.net.Inet4Address

internal object P {
    const val BG = "#F2F1EE"
    const val SURFACE = "#FFFFFF"
    const val WELL = "#ECEAE5"
    const val TRACK = "#E5E2DA"
    const val BORDER = "#E3E0D9"

    const val CABIN = "#151821"
    const val CABIN_WELL = "#1F2433"
    const val CABIN_BORDER = "#2B3245"
    const val CABIN_MUTED = "#98A1B3"

    const val TEXT = "#161922"
    const val TEXT_SEC = "#5A6072"
    const val MUTED = "#8C93A4"

    const val CYAN = "#00B8E6"
    const val CYAN_BRIGHT = "#00C8F0"
    const val CYAN_SOFT = "#E6F8FC"
    const val CYAN_INK = "#007A99"

    const val CORAL = "#FF4554"
    const val CORAL_SOFT = "#FFF0F1"
    const val CORAL_INK = "#C92A37"

    const val MINT = "#10D088"
    const val MINT_SOLID = "#0EA571"
    const val MINT_INK = "#047857"
    const val MINT_SOFT = "#E8FBF3"
    const val AMBER = "#F59E0B"
}

internal class WinkLogoView(context: Context) : View(context) {
    private val paint = Paint(Paint.ANTI_ALIAS_FLAG)
    private val rect = RectF()
    private val winkRect = RectF()

    override fun onDraw(canvas: Canvas) {
        super.onDraw(canvas)
        val s = minOf(width, height) / 32f
        canvas.save()
        canvas.scale(s, s)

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
        canvas.restore()
    }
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
    val ctx = this
    return LinearLayout(ctx).apply {
        orientation = LinearLayout.VERTICAL
        background = ctx.roundedSurface(P.CABIN, null, 22f, 0)
        elevation = ctx.dp(4).toFloat()
        setPadding(ctx.dp(18), ctx.dp(12), ctx.dp(18), ctx.dp(16))

        // Signature Joy-Con Twin-Color Rail
        val rail = LinearLayout(ctx).apply {
            orientation = LinearLayout.HORIZONTAL
        }
        val left = View(ctx).apply { background = ctx.roundedSurface(P.CYAN_BRIGHT, null, 999f, 0) }
        val right = View(ctx).apply { background = ctx.roundedSurface(P.CORAL, null, 999f, 0) }
        rail.addView(left, LinearLayout.LayoutParams(0, ctx.dp(4), 1f).apply { rightMargin = ctx.dp(6) })
        rail.addView(right, LinearLayout.LayoutParams(0, ctx.dp(4), 1f))
        addView(rail, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ctx.dp(4)).apply {
            bottomMargin = ctx.dp(14)
        })
    }
}

internal fun Context.makeWhiteCard(): LinearLayout {
    val ctx = this
    return LinearLayout(ctx).apply {
        orientation = LinearLayout.VERTICAL
        background = ctx.roundedSurface(P.SURFACE, P.BORDER, 20f, 1)
        elevation = ctx.dp(1).toFloat()
        setPadding(ctx.dp(16), ctx.dp(16), ctx.dp(16), ctx.dp(16))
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
        setPadding(ctx.dp(8), ctx.dp(10), ctx.dp(8), ctx.dp(10))
        stateListAnimator = null
        setOnClickListener { onClick() }
    }
}

internal fun Context.styleTabButton(btn: Button, active: Boolean) {
    if (active) {
        btn.setTextColor(Color.parseColor(P.TEXT))
        btn.background = roundedSurface(P.SURFACE, null, 999f, 0)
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
        textSize = 14f
        typeface = Typeface.DEFAULT_BOLD
        isAllCaps = false
        minHeight = 0
        minimumHeight = 0
        setTextColor(Color.parseColor(textHex))
        background = ctx.rippleSurface(fillHex, null, "#28FFFFFF", 16f)
        stateListAnimator = null
        setOnClickListener { onClick() }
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
        textSize = 11.5f
        typeface = Typeface.DEFAULT_BOLD
        isAllCaps = false
        minHeight = 0
        minimumHeight = 0
        minWidth = 0
        minimumWidth = 0
        setPadding(ctx.dp(10), ctx.dp(5), ctx.dp(10), ctx.dp(5))
        setTextColor(Color.parseColor(textHex))
        background = ctx.rippleSurface(fillHex, null, "#18FFFFFF", 999f)
        stateListAnimator = null
        setOnClickListener { onClick() }
    }
}

internal fun Context.styleFilterPill(btn: Button, active: Boolean) {
    btn.setTextColor(Color.parseColor(if (active) P.CYAN_INK else P.TEXT_SEC))
    btn.background = rippleSurface(if (active) P.CYAN_SOFT else P.WELL, null, "#140F172A", 999f)
}

internal fun Context.makeEditText(hintStr: String): EditText {
    val ctx = this
    return EditText(ctx).apply {
        hint = hintStr
        textSize = 13f
        isSingleLine = true
        setTextColor(Color.parseColor(P.TEXT))
        setHintTextColor(Color.parseColor(P.MUTED))
        background = ctx.roundedSurface(P.WELL, null, 12f, 0)
        setPadding(ctx.dp(13), ctx.dp(11), ctx.dp(13), ctx.dp(11))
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
