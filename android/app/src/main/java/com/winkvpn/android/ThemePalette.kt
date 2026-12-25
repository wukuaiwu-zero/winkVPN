package com.winkvpn.android

import android.content.SharedPreferences

internal enum class AppTheme(val id: String, val label: String, val chipText: String) {
    GLASS("glass", "液态玻璃", "◈ 液态玻璃"),
    QUANTUM("quantum", "量子星轨", "✦ 量子星轨"),
    SILVER("silver", "银白极昼", "☀ 银白极昼"),
    SWITCH("switch", "Switch OLED", "◐ 暖陶瓷"),
    KIRBY("kirby", "星之卡比", "★ 星之卡比");

    companion object {
        fun fromId(id: String?): AppTheme {
            return when (id) {
                GLASS.id -> GLASS
                SILVER.id -> SILVER
                SWITCH.id -> SWITCH
                KIRBY.id -> KIRBY
                else -> QUANTUM
            }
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

    private val QUANTUM_PALETTE = ThemePalette(
        isDark = true,
        isCabinDark = true,
        bg = "#0B0D13",
        surface = "#111522",
        surfaceHover = "#161C2E",
        well = "#161C2E",
        track = "#151A2B",
        border = "#232B44",
        cabin = "#0F1320",
        cabinWell = "#141A2C",
        cabinBorder = "#2B365E",
        cabinText = "#FFFFFF",
        cabinMuted = "#94A3B8",
        cabinChipBg = "#1FFFFFFF",
        cabinChipText = "#E2E8F0",
        text = "#F8FAFC",
        textSec = "#94A3B8",
        muted = "#64748B",
        indigo = "#6366F1",
        cyan = "#00D2FF",
        cyanBright = "#22E3FF",
        cyanSoft = "#142A3A",
        cyanInk = "#67E8F9",
        onCyan = "#04131A",
        coral = "#FF4D6A",
        coralSoft = "#2B1822",
        coralInk = "#FDA4AF",
        mint = "#10D088",
        mintSolid = "#0EA571",
        mintInk = "#34E0A1",
        mintSoft = "#112924",
        amber = "#F59E0B",
        warnInk = "#FBBF24",
        ripple = "#266366F1",
        railLeft = "#6366F1",
        railRight = "#00D2FF",
        orbRingA = "#6366F1",
        orbRingB = "#00D2FF",
        orbGold = "#F59E0B",
        orbTrack = "#2A94A3B8",
        orbCoreFill = "#111629",
        orbActiveColor = "#00D2FF",
        solidBtnBg = "#6366F1",
        solidBtnText = "#FFFFFF",
        boostOnBg = "#0EA571",
        boostOnText = "#FFFFFF",
        natGood = "#34E0A1",
        natGoodBg = "#2210D088",
        natWarn = "#FBBF24",
        natBad = "#FF6B78",
        waveGrid = "#1E94A3B8",
        badgeBg = "#1C2338",
        badgeText = "#E2E8F0",
        dividerHex = "#2494A3B8"
    )

    private val SILVER_PALETTE = ThemePalette(
        isDark = false,
        isCabinDark = false,
        bg = "#F4F6FA",
        surface = "#FFFFFF",
        surfaceHover = "#F4F7FC",
        well = "#E9EDF5",
        track = "#E5EAF4",
        border = "#DCE3EE",
        cabin = "#FFFFFF",
        cabinWell = "#F4F7FC",
        cabinBorder = "#DCE3EE",
        cabinText = "#1E293B",
        cabinMuted = "#64748B",
        cabinChipBg = "#E9EDF5",
        cabinChipText = "#334155",
        text = "#1E293B",
        textSec = "#475569",
        muted = "#64748B",
        indigo = "#0066FF",
        cyan = "#0066FF",
        cyanBright = "#00B4D8",
        cyanSoft = "#EAF2FF",
        cyanInk = "#0052CC",
        onCyan = "#FFFFFF",
        coral = "#E11D48",
        coralSoft = "#FFF1F2",
        coralInk = "#BE123C",
        mint = "#10B981",
        mintSolid = "#059669",
        mintInk = "#047857",
        mintSoft = "#ECFDF5",
        amber = "#F59E0B",
        warnInk = "#B45309",
        ripple = "#180066FF",
        railLeft = "#0066FF",
        railRight = "#00B4D8",
        orbRingA = "#0066FF",
        orbRingB = "#00B4D8",
        orbGold = "#38BDF8",
        orbTrack = "#1A0F172A",
        orbCoreFill = "#FFFFFF",
        orbActiveColor = "#0066FF",
        solidBtnBg = "#0066FF",
        solidBtnText = "#FFFFFF",
        boostOnBg = "#0066FF",
        boostOnText = "#FFFFFF",
        natGood = "#059669",
        natGoodBg = "#2210B981",
        natWarn = "#D97706",
        natBad = "#E11D48",
        waveGrid = "#180F172A",
        badgeBg = "#E9EDF5",
        badgeText = "#334155",
        dividerHex = "#140F172A"
    )

    private val SWITCH_PALETTE = ThemePalette(
        isDark = false,
        isCabinDark = true,
        bg = "#F2F1EE",
        surface = "#FFFFFF",
        surfaceHover = "#F7F6F3",
        well = "#ECEAE5",
        track = "#E5E2DA",
        border = "#E3E0D9",
        cabin = "#151821",
        cabinWell = "#1F2433",
        cabinBorder = "#2B3245",
        cabinText = "#FFFFFF",
        cabinMuted = "#98A1B3",
        cabinChipBg = "#1FFFFFFF",
        cabinChipText = "#E2E8F0",
        text = "#161922",
        textSec = "#5A6072",
        muted = "#8C93A4",
        indigo = "#00B8E6",
        cyan = "#00B8E6",
        cyanBright = "#00C8F0",
        cyanSoft = "#E6F8FC",
        cyanInk = "#007A99",
        onCyan = "#09131B",
        coral = "#FF4554",
        coralSoft = "#FFF0F1",
        coralInk = "#C92A37",
        mint = "#10D088",
        mintSolid = "#0EA571",
        mintInk = "#047857",
        mintSoft = "#E8FBF3",
        amber = "#F59E0B",
        warnInk = "#B45309",
        ripple = "#140F172A",
        railLeft = "#00C8F0",
        railRight = "#FF4554",
        orbRingA = "#00C8F0",
        orbRingB = "#FF4554",
        orbGold = "#10D088",
        orbTrack = "#28FFFFFF",
        orbCoreFill = "#181C28",
        orbActiveColor = "#10D088",
        solidBtnBg = "#151821",
        solidBtnText = "#FFFFFF",
        boostOnBg = "#0EA571",
        boostOnText = "#FFFFFF",
        natGood = "#34E0A1",
        natGoodBg = "#2210D088",
        natWarn = "#FBBF24",
        natBad = "#FF6B78",
        waveGrid = "#14FFFFFF",
        badgeBg = "#1FFFFFFF",
        badgeText = "#E2E8F0",
        dividerHex = "#14FFFFFF"
    )

    private val KIRBY_PALETTE = ThemePalette(
        isDark = true,
        isCabinDark = true,
        bg = "#161224",
        surface = "#1F1932",
        surfaceHover = "#282040",
        well = "#282040",
        track = "#221B38",
        border = "#3D315C",
        cabin = "#1D1732",
        cabinWell = "#261E3E",
        cabinBorder = "#4A3A6E",
        cabinText = "#FFF9FA",
        cabinMuted = "#C4B5DC",
        cabinChipBg = "#29FFB7D5",
        cabinChipText = "#FFE4EF",
        text = "#FFF9FA",
        textSec = "#C4B5DC",
        muted = "#9584B3",
        indigo = "#B388FF",
        cyan = "#FFB7D5",
        cyanBright = "#FFE066",
        cyanSoft = "#2E2142",
        cyanInk = "#FFD1E3",
        onCyan = "#2B1024",
        coral = "#FF6B93",
        coralSoft = "#331A2B",
        coralInk = "#FFB3C7",
        mint = "#6CE5B1",
        mintSolid = "#3CC892",
        mintInk = "#7EF0C0",
        mintSoft = "#16302A",
        amber = "#FFE066",
        warnInk = "#FFE066",
        ripple = "#26FFB7D5",
        railLeft = "#FFB7D5",
        railRight = "#FFE066",
        orbRingA = "#B388FF",
        orbRingB = "#FFB7D5",
        orbGold = "#FFE066",
        orbTrack = "#38FFB7D5",
        orbCoreFill = "#1C1530",
        orbActiveColor = "#FFE066",
        solidBtnBg = "#FFB7D5",
        solidBtnText = "#2B1024",
        boostOnBg = "#FFE066",
        boostOnText = "#2B1024",
        natGood = "#7EF0C0",
        natGoodBg = "#286CE5B1",
        natWarn = "#FFE066",
        natBad = "#FF8FAF",
        waveGrid = "#22FFB7D5",
        badgeBg = "#2E2448",
        badgeText = "#FFE4EF",
        dividerHex = "#29FFB7D5"
    )

    private val GLASS_PALETTE = QUANTUM_PALETTE.copy(
        bg = "#0B0B0E", surface = "#282837", well = "#54FFFFFF",
        border = "#42FFFFFF", cabinWell = "#33101731", cabinBorder = "#40FFFFFF",
        textSec = "#DEE6FF", muted = "#C4CCE1", cabinMuted = "#CDD6EF",
        cyan = "#86DAFF", cyanInk = "#BCEAFF", solidBtnBg = "#B9E5FF",
        solidBtnText = "#092649", orbRingA = "#98EFFF", orbRingB = "#C8B6FF",
        orbCoreFill = "#40253864", dividerHex = "#33FFFFFF"
    )

    @Volatile
    var currentTheme: AppTheme = AppTheme.QUANTUM
        private set

    val palette: ThemePalette
        get() = when (currentTheme) {
            AppTheme.GLASS -> GLASS_PALETTE
            AppTheme.QUANTUM -> QUANTUM_PALETTE
            AppTheme.SILVER -> SILVER_PALETTE
            AppTheme.SWITCH -> SWITCH_PALETTE
            AppTheme.KIRBY -> KIRBY_PALETTE
        }

    fun init(prefs: SharedPreferences) {
        currentTheme = AppTheme.fromId(prefs.getString(PREF_KEY, AppTheme.GLASS.id))
    }

    fun toggle(prefs: SharedPreferences): AppTheme {
        val next = when (currentTheme) {
            AppTheme.QUANTUM -> AppTheme.SILVER
            AppTheme.SILVER -> AppTheme.SWITCH
            AppTheme.SWITCH -> AppTheme.KIRBY
            AppTheme.KIRBY -> AppTheme.GLASS
            AppTheme.GLASS -> AppTheme.QUANTUM
        }
        currentTheme = next
        prefs.edit().putString(PREF_KEY, next.id).apply()
        return next
    }
}
