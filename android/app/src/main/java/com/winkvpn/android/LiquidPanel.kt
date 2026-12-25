package com.winkvpn.android

import android.content.Context
import android.widget.LinearLayout
import dev.liquidglass.components.GlassCard
import dev.liquidglass.core.GlassSurface

internal fun Context.liquidPanel() = GlassCard(this).apply {
    orientation = LinearLayout.VERTICAL
    glassSurface = GlassSurface.HYBRID
    optics = optics.copy(bevelDp = 5f, refractionDp = 3f, frostAmount = .26f, rimIntensity = .32f)
    shadowInsetDp = 2f
    shadowOpacity = 0f
    cornerRadiusDp = 24f
    foreground = android.graphics.drawable.InsetDrawable(
        context.roundedSurface("#00000000", "#33D6EBFF", 24f, 1), context.dp(2)
    )
}
