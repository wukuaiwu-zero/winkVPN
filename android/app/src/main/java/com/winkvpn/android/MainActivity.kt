package com.winkvpn.android

import android.content.Context
import android.graphics.Color
import android.graphics.Typeface
import android.os.Bundle
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.Button
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import androidx.appcompat.app.AppCompatActivity
import androidx.core.view.WindowCompat

import dev.liquidglass.components.GlassTabs
import dev.liquidglass.core.GlassBackdropLayout
import dev.liquidglass.core.GlassConfig
import dev.liquidglass.demo.BackdropCanvasView
import dev.liquidglass.demo.DemoBackdropStyle

class MainActivity : AppCompatActivity() {

    private val prefs by lazy { getSharedPreferences("winkvpn", Context.MODE_PRIVATE) }

    // Tab state ("proxy" default on first run, remembered across launches)
    private var activeTab = TAB_PROXY

    private lateinit var rootLayout: LinearLayout
    private var glassTabs: GlassTabs? = null
    private lateinit var tabProxyBtn: Button
    private lateinit var tabRemoteBtn: Button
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
        setTheme(
            when (ThemeStore.currentTheme) {
                AppTheme.GLASS, AppTheme.QUANTUM -> R.style.Theme_WinkVPN
                AppTheme.SILVER -> R.style.Theme_WinkVPN_Silver
                AppTheme.SWITCH -> R.style.Theme_WinkVPN_Switch
                AppTheme.KIRBY -> R.style.Theme_WinkVPN_Kirby
            }
        )
        super.onCreate(savedInstanceState)

        window.statusBarColor = Color.parseColor(P.BG)
        window.navigationBarColor = Color.parseColor(P.BG)
        WindowCompat.getInsetsController(window, window.decorView).apply {
            isAppearanceLightStatusBars = !P.IS_DARK
            isAppearanceLightNavigationBars = !P.IS_DARK
        }

        val glass = ThemeStore.currentTheme == AppTheme.GLASS
        if (glass) GlassConfig.isDark = true
        rootLayout = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            if (!glass) setBackgroundColor(Color.parseColor(P.BG))
            setPadding(dp(16), dp(14), dp(16), 0)
        }

        // Brand Header
        val header = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(dp(2), 0, dp(2), dp(14))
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
        val themeSwitchBtn = TextView(this).apply {
            text = ThemeStore.currentTheme.chipText
            textSize = 11f
            typeface = Typeface.DEFAULT_BOLD
            val isSilver = ThemeStore.currentTheme == AppTheme.SILVER
            setTextColor(Color.parseColor(if (P.IS_DARK || isSilver) P.CYAN_INK else P.TEXT_SEC))
            background = rippleSurface(if (isSilver) P.SURFACE else P.WELL, P.BORDER, P.RIPPLE, 999f)
            setPadding(dp(11), dp(6), dp(11), dp(6))
            setOnClickListener {
                it.hapticTap()
                val next = ThemeStore.toggle(prefs)
                toast("已切换至 ${next.label} 主题")
                recreate()
            }
        }
        header.addView(logoWrap, LinearLayout.LayoutParams(dp(38), dp(38)).apply { rightMargin = dp(10) })
        header.addView(brandTitle, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        header.addView(themeSwitchBtn)
        rootLayout.addView(header)

        // 2-Tab Segmented Switcher (Proxy first, remembered across launches)
        if (glass) {
            val tabs = GlassTabs(this).apply {
                options = listOf("手机代理", "遥控电脑")
                onSelectionChanged = { index, _ ->
                    val target = if (index == 0) TAB_PROXY else TAB_REMOTE
                    if (activeTab != target) switchTab(target)
                }
            }
            glassTabs = tabs
            rootLayout.addView(tabs, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(52)).apply {
                bottomMargin = dp(14)
            })
        } else {
            val tabBar = LinearLayout(this).apply {
                orientation = LinearLayout.HORIZONTAL
                setPadding(dp(4), dp(4), dp(4), dp(4))
                background = roundedSurface(P.TRACK, null, 999f, 0)
            }
            tabProxyBtn = makeTabButton("手机代理") { switchTab(TAB_PROXY) }
            tabRemoteBtn = makeTabButton("遥控电脑") { switchTab(TAB_REMOTE) }
            tabBar.addView(tabProxyBtn, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f).apply { rightMargin = dp(3) })
            tabBar.addView(tabRemoteBtn, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
            rootLayout.addView(
                tabBar,
                LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
                    bottomMargin = dp(14)
                }
            )
        }

        proxyTab = ProxyTabController(this, prefs, rootLayout)
        remoteTab = RemoteTabController(this, prefs, rootLayout)
        proxyScroll = proxyTab.buildView()
        remoteScroll = remoteTab.buildView()
        rootLayout.addView(proxyScroll, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f))
        rootLayout.addView(remoteScroll, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f))

        if (glass) {
            setContentView(GlassBackdropLayout(this).apply {
                addView(BackdropCanvasView(context).apply { style = DemoBackdropStyle.AURORA })
                addView(rootLayout)
            })
        } else {
            setContentView(rootLayout)
        }
        proxyTab.loadSavedPrefs()
        remoteTab.loadSavedPrefs()

        // Restore last active tab (default: "proxy")
        val savedTab = prefs.getString("last_tab", TAB_PROXY) ?: TAB_PROXY
        switchTab(if (intent.getBooleanExtra("remote", false) || savedTab == TAB_REMOTE) TAB_REMOTE else TAB_PROXY, save = false)
        proxyTab.refreshUI()
        remoteTab.updateHeader()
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
        val tabs = glassTabs
        if (tabs != null) {
            tabs.selectedIndex = if (isProxy) 0 else 1
        } else {
            styleTabButton(tabProxyBtn, isProxy)
            styleTabButton(tabRemoteBtn, !isProxy)
        }

        if (isProxy) {
            remoteTab.stopPolling()
            proxyTab.refreshUI()
        } else {
            remoteTab.updateHeader()
            remoteTab.startPolling()
        }
    }
}
