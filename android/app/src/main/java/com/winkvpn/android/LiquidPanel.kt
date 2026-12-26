package com.winkvpn.android

import android.content.Context
import android.widget.LinearLayout
import dev.liquidglass.components.GlassCard
import dev.liquidglass.core.GlassSurface

internal fun Context.liquidPanel() = GlassCard(this).apply {
    orientation = LinearLayout.VERTICAL
    glassSurface = GlassSurface.HYBRID
    optics = if (P.IS_DARK) {
        optics.copy(bevelDp = 5f, refractionDp = 3f, frostAmount = .26f, rimIntensity = .32f)
    } else {
        optics.copy(bevelDp = 6f, refractionDp = 3.5f, frostAmount = .46f, rimIntensity = .44f)
    }
    shadowInsetDp = 2f
    shadowOpacity = if (P.IS_DARK) 0f else 0.08f
    cornerRadiusDp = 24f
    val borderHex = if (P.IS_DARK) "#33D6EBFF" else "#B8FFFFFF"
    foreground = android.graphics.drawable.InsetDrawable(
        context.roundedSurface("#00000000", borderHex, 24f, 1), context.dp(2)
    )
}
