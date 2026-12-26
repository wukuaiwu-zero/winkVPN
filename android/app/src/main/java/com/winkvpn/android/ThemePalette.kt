package com.winkvpn.android

import android.content.SharedPreferences

internal enum class AppTheme(val id: String, val label: String, val isDark: Boolean) {
    DARK("glass_dark", "深色玻璃", true),
    LIGHT("glass_light", "浅色玻璃", false);

    fun toggled(): AppTheme = if (this == DARK) LIGHT else DARK

    companion object {
        fun fromId(id: String?): AppTheme = when (id) {
            LIGHT.id, "light", "silver", "switch" -> LIGHT
            else -> DARK
        }
    }
}

internal data class ThemePalette(
    val isDark: Boolean,
    val isCabinDark: Boolean,
    val bg: String,
    val surface: String,
    val surfaceHover: String,
    val well: String,
    val track: String,
    val border: String,
    val cabin: String,
    val cabinWell: String,
    val cabinBorder: String,
    val cabinText: String,
    val cabinMuted: String,
    val cabinChipBg: String,
    val cabinChipText: String,
    val text: String,
    val textSec: String,
    val muted: String,
    val indigo: String,
    val cyan: String,
    val cyanBright: String,
    val cyanSoft: String,
    val cyanInk: String,
    val onCyan: String,
    val coral: String,
    val coralSoft: String,
    val coralInk: String,
    val mint: String,
    val mintSolid: String,
    val mintInk: String,
    val mintSoft: String,
    val amber: String,
    val warnInk: String,
    val ripple: String,
    val railLeft: String,
    val railRight: String,
    val orbRingA: String,
    val orbRingB: String,
    val orbGold: String,
    val orbTrack: String,
    val orbCoreFill: String,
    val orbActiveColor: String,
    val solidBtnBg: String,
    val solidBtnText: String,
    val boostOnBg: String,
    val boostOnText: String,
    val natGood: String,
    val natGoodBg: String,
    val natWarn: String,
    val natBad: String,
    val waveGrid: String,
    val badgeBg: String,
    val badgeText: String,
    val dividerHex: String
)

internal object ThemeStore {
    private const val PREF_KEY = "app_theme"

    private val GLASS_DARK_PALETTE = ThemePalette(
        isDark = true,
        isCabinDark = true,
        bg = "#0B0B0E",
        surface = "#282837",
        surfaceHover = "#33364C",
        well = "#42101B3D",
        track = "#2618223C",
        border = "#42FFFFFF",
        cabin = "#24141D35",
        cabinWell = "#33101731",
        cabinBorder = "#40FFFFFF",
        cabinText = "#FFFFFF",
        cabinMuted = "#CDD6EF",
        cabinChipBg = "#26FFFFFF",
        cabinChipText = "#EEF4FF",
        text = "#F8FAFC",
        textSec = "#DEE6FF",
        muted = "#C4CCE1",
        indigo = "#818CF8",
        cyan = "#86DAFF",
        cyanBright = "#5BE6FF",
        cyanSoft = "#2E1C4A6E",
        cyanInk = "#BCEAFF",
        onCyan = "#05192B",
        coral = "#FF5C77",
        coralSoft = "#2B1822",
        coralInk = "#FDA4AF",
        mint = "#10D088",
        mintSolid = "#0EA571",
        mintInk = "#34E0A1",
        mintSoft = "#112924",
        amber = "#F59E0B",
        warnInk = "#FBBF24",
        ripple = "#2E86DAFF",
        railLeft = "#86DAFF",
        railRight = "#C8B6FF",
        orbRingA = "#98EFFF",
        orbRingB = "#C8B6FF",
        orbGold = "#F59E0B",
        orbTrack = "#2E98EFFF",
        orbCoreFill = "#40253864",
        orbActiveColor = "#5BE6FF",
        solidBtnBg = "#B9E5FF",
        solidBtnText = "#092649",
        boostOnBg = "#0EA571",
        boostOnText = "#FFFFFF",
        natGood = "#34E0A1",
        natGoodBg = "#2410D088",
        natWarn = "#FBBF24",
        natBad = "#FF6B78",
        waveGrid = "#22FFFFFF",
        badgeBg = "#28FFFFFF",
        badgeText = "#EEF4FF",
        dividerHex = "#33FFFFFF"
    )

    private val GLASS_LIGHT_PALETTE = ThemePalette(
        isDark = false,
        isCabinDark = false,
        bg = "#F1F5FB",
        surface = "#B8FFFFFF",
        surfaceHover = "#D6FFFFFF",
        well = "#7CFFFFFF",
        track = "#66E2EBF8",
        border = "#300F172A",
        cabin = "#CCFFFFFF",
        cabinWell = "#7AFFFFFF",
        cabinBorder = "#280F172A",
        cabinText = "#0F172A",
        cabinMuted = "#475569",
        cabinChipBg = "#9CE6EFFC",
        cabinChipText = "#1E293B",
        text = "#0F172A",
        textSec = "#334155",
        muted = "#64748B",
        indigo = "#4F46E5",
        cyan = "#0284C7",
        cyanBright = "#0284C7",
        cyanSoft = "#220284C7",
        cyanInk = "#0369A1",
        onCyan = "#FFFFFF",
        coral = "#E11D48",
        coralSoft = "#20E11D48",
        coralInk = "#BE123C",
        mint = "#059669",
        mintSolid = "#059669",
        mintInk = "#047857",
        mintSoft = "#20059669",
        amber = "#D97706",
        warnInk = "#B45309",
        ripple = "#1E0284C7",
        railLeft = "#0284C7",
        railRight = "#7C3AED",
        orbRingA = "#0284C7",
        orbRingB = "#7C3AED",
        orbGold = "#F59E0B",
        orbTrack = "#220F172A",
        orbCoreFill = "#D8F4F9FF",
        orbActiveColor = "#0088FF",
        solidBtnBg = "#0A84FF",
        solidBtnText = "#FFFFFF",
        boostOnBg = "#059669",
        boostOnText = "#FFFFFF",
        natGood = "#047857",
        natGoodBg = "#2210B981",
        natWarn = "#D97706",
        natBad = "#E11D48",
        waveGrid = "#1C0F172A",
        badgeBg = "#99FFFFFF",
        badgeText = "#1E293B",
        dividerHex = "#1E0F172A"
    )

    @Volatile
    var currentTheme: AppTheme = AppTheme.DARK
        private set

    val palette: ThemePalette
        get() = when (currentTheme) {
            AppTheme.DARK -> GLASS_DARK_PALETTE
            AppTheme.LIGHT -> GLASS_LIGHT_PALETTE
        }

    fun init(prefs: SharedPreferences) {
        currentTheme = AppTheme.fromId(prefs.getString(PREF_KEY, AppTheme.DARK.id))
    }

    fun select(prefs: SharedPreferences, theme: AppTheme) {
        currentTheme = theme
        prefs.edit().putString(PREF_KEY, theme.id).apply()
    }
}
