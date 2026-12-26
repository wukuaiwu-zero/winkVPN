package com.winkvpn.android

import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Typeface
import android.os.Bundle
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import androidx.appcompat.app.AppCompatActivity
import androidx.core.view.WindowCompat
import dev.liquidglass.components.GlassTabs
import dev.liquidglass.core.GlassBackdropLayout
import dev.liquidglass.core.GlassConfig
import dev.liquidglass.core.GlassIconType
import dev.liquidglass.core.GlassIcons
import dev.liquidglass.demo.BackdropCanvasView
import dev.liquidglass.demo.DemoBackdropStyle

class MainActivity : AppCompatActivity() {

    private val prefs by lazy { getSharedPreferences("winkvpn", Context.MODE_PRIVATE) }

    // Tab state ("proxy" default on first run, remembered across launches)
    private var activeTab = TAB_PROXY

    private lateinit var rootLayout: LinearLayout
    private lateinit var glassTabs: GlassTabs
    private lateinit var proxyScroll: ScrollView
    private lateinit var remoteScroll: ScrollView
    private lateinit var proxyTab: ProxyTabController
    private lateinit var remoteTab: RemoteTabController

    companion object {
        private const val TAB_PROXY = "proxy"
        private const val TAB_REMOTE = "remote"
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        ThemeStore.init(prefs)
        setTheme(if (ThemeStore.currentTheme.isDark) R.style.Theme_WinkVPN else R.style.Theme_WinkVPN_Light)
        super.onCreate(savedInstanceState)

        window.statusBarColor = Color.parseColor(P.BG)
        window.navigationBarColor = Color.parseColor(P.BG)
        WindowCompat.getInsetsController(window, window.decorView).apply {
            isAppearanceLightStatusBars = !P.IS_DARK
            isAppearanceLightNavigationBars = !P.IS_DARK
        }

        GlassConfig.isDark = P.IS_DARK
        rootLayout = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(16), dp(14), dp(16), 0)
        }

        // Brand Header
        val header = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(dp(2), 0, dp(2), dp(10))
        }
        val logoWrap = FrameLayout(this).apply {
            background = roundedSurface(P.SURFACE, P.BORDER, 12f, 1)
            elevation = dp(1).toFloat()
            addView(
                WinkLogoView(this@MainActivity),
                FrameLayout.LayoutParams(dp(22), dp(22), Gravity.CENTER)
            )
        }
        val brandTitle = TextView(this).apply {
            text = "WinkVPN"
            textSize = 18f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.TEXT))
        }
        val themeToggle = FrameLayout(this).apply {
            contentDescription = if (P.IS_DARK) "切换到浅色玻璃" else "切换到深色玻璃"
            background = rippleSurface(P.WELL, P.BORDER, P.RIPPLE, 999f)
            addView(
                object : View(this@MainActivity) {
                    override fun onDraw(canvas: Canvas) {
                        GlassIcons.draw(
                            canvas,
                            if (P.IS_DARK) GlassIconType.SUN else GlassIconType.MOON,
                            width / 2f,
                            height / 2f,
                            width.toFloat(),
                            Color.parseColor(P.CYAN_INK),
                            dp(2).toFloat()
                        )
                    }
                },
                FrameLayout.LayoutParams(dp(20), dp(20), Gravity.CENTER)
            )
            setOnClickListener {
                it.hapticTap()
                applyTheme(ThemeStore.currentTheme.toggled())
            }
        }
        val more = TextView(this).apply {
            text = "•••"
            textSize = 18f
            gravity = Gravity.CENTER
            contentDescription = "更多设置"
            setTextColor(Color.parseColor(P.TEXT))
            background = rippleSurface(P.WELL, P.BORDER, P.RIPPLE, 999f)
            setOnClickListener { showMenu(it) }
        }
        header.addView(logoWrap, LinearLayout.LayoutParams(dp(38), dp(38)).apply { rightMargin = dp(10) })
        header.addView(brandTitle, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        header.addView(themeToggle, LinearLayout.LayoutParams(dp(40), dp(40)).apply { rightMargin = dp(8) })
        header.addView(more, LinearLayout.LayoutParams(dp(48), dp(40)))
        rootLayout.addView(header)

        // Liquid Glass 2-Tab Segmented Switcher (62dp intrinsic height preserves +35% travel lens)
        glassTabs = GlassTabs(this).apply {
            options = listOf("手机代理", "遥控电脑")
            onSelectionChanged = { index, _ ->
                val target = if (index == 0) TAB_PROXY else TAB_REMOTE
                if (activeTab != target) switchTab(target)
            }
        }
        rootLayout.addView(
            glassTabs,
            LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
                bottomMargin = dp(8)
            }
        )

        proxyTab = ProxyTabController(this, prefs)
        remoteTab = RemoteTabController(this, prefs, rootLayout)
        proxyScroll = proxyTab.buildView()
        remoteScroll = remoteTab.buildView()
        rootLayout.addView(proxyScroll, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f))
        rootLayout.addView(remoteScroll, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f))

        setContentView(GlassBackdropLayout(this).apply {
            addView(BackdropCanvasView(context).apply { style = DemoBackdropStyle.AURORA })
            addView(rootLayout)
        })
        proxyTab.loadSavedPrefs()
        remoteTab.loadSavedPrefs()

        // Restore last active tab (default: "proxy")
        val savedTab = prefs.getString("last_tab", TAB_PROXY) ?: TAB_PROXY
        switchTab(if (intent.getBooleanExtra("remote", false) || savedTab == TAB_REMOTE) TAB_REMOTE else TAB_PROXY, save = false)
        proxyTab.refreshUI()
        remoteTab.updateHeader()
    }

    private fun applyTheme(theme: AppTheme) {
        if (theme != ThemeStore.currentTheme) {
            ThemeStore.select(prefs, theme)
            recreate()
        }
    }

    private fun showMenu(anchor: View) {
        showWinkMenu(anchor, if (activeTab == TAB_PROXY) proxyTab else null) { theme ->
            applyTheme(theme)
        }
    }

    override fun onNewIntent(intent: android.content.Intent) {
        super.onNewIntent(intent)
        if (intent.getBooleanExtra("remote", false)) switchTab(TAB_REMOTE)
    }

    override fun onResume() {
        super.onResume()
        proxyTab.refreshUI()
        if (activeTab == TAB_REMOTE) {
            remoteTab.startPolling()
        }
    }

    override fun onPause() {
        super.onPause()
        remoteTab.stopPolling()
    }

    private fun switchTab(tab: String, save: Boolean = true) {
        activeTab = tab
        if (save) prefs.edit().putString("last_tab", tab).apply()

        val isProxy = tab == TAB_PROXY
        proxyScroll.visibility = if (isProxy) View.VISIBLE else View.GONE
        remoteScroll.visibility = if (isProxy) View.GONE else View.VISIBLE
        glassTabs.selectedIndex = if (isProxy) 0 else 1

        if (isProxy) {
            remoteTab.stopPolling()
            proxyTab.refreshUI()
        } else {
            remoteTab.updateHeader()
            remoteTab.startPolling()
        }
    }
}
