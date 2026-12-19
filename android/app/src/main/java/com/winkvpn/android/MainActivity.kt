package com.winkvpn.android

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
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
import android.os.Bundle
import android.text.TextUtils
import android.transition.AutoTransition
import android.transition.TransitionManager
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.Button
import android.widget.EditText
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import android.widget.Toast
import androidx.appcompat.app.AlertDialog
import androidx.appcompat.app.AppCompatActivity
import androidx.core.content.ContextCompat
import androidx.core.view.WindowCompat
import androidx.lifecycle.lifecycleScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import java.net.Inet4Address

class MainActivity : AppCompatActivity() {

    private val prefs by lazy { getSharedPreferences("winkvpn", Context.MODE_PRIVATE) }

    // Tab state ("proxy" default on first run, remembered across launches)
    private var activeTab = TAB_PROXY

    // Standalone proxy state
    private var parsedNodes: List<SubNode> = emptyList()
    private var selectedProxyTag: String = ""
    private var subExpanded = true

    // Remote PC native control state
    private var remoteConfigExpanded = false
    private var remoteFilterGaming = true
    private var remoteStatus: RemoteStatus? = null
    private var remoteDelays = mutableMapOf<String, Int>()
    private var remoteOnline = false
    private var pollingJob: Job? = null
    private var wakePollJob: Job? = null
    private var isBusyAction = false

    // Shared chrome
    private lateinit var rootLayout: LinearLayout
    private lateinit var tabProxyBtn: Button
    private lateinit var tabRemoteBtn: Button
    private lateinit var proxyScroll: ScrollView
    private lateinit var remoteScroll: ScrollView

    // Tab 0: Standalone Phone Proxy views
    private lateinit var proxyBadgePill: TextView
    private lateinit var proxyIpVal: TextView
    private lateinit var proxyPortVal: TextView
    private lateinit var proxyToggleBtn: Button
    private lateinit var proxyNodeNameText: TextView
    private lateinit var proxyNodeMetaText: TextView
    private lateinit var proxySubToggleBtn: TextView
    private lateinit var proxySubBody: LinearLayout
    private lateinit var subUrlInput: EditText
    private lateinit var fetchBtn: Button

    // Tab 1: Pure Native Remote PC views
    private lateinit var remoteTargetDot: View
    private lateinit var remoteTargetTitle: TextView
    private lateinit var remoteConfigToggleBtn: Button
    private lateinit var remoteConfigCard: LinearLayout
    private lateinit var pcIpInput: EditText
    private lateinit var pcPortInput: EditText
    private lateinit var pcMacInput: EditText
    private lateinit var remoteOfflineDeck: LinearLayout
    private lateinit var remoteOfflineHint: TextView
    private lateinit var remoteWakeBtn: Button
    private lateinit var remoteRetryBtn: Button
    private lateinit var remoteOnlineWrap: LinearLayout
    private lateinit var remoteNodeRegion: TextView
    private lateinit var remoteNodeName: TextView
    private lateinit var remoteNodeProto: TextView
    private lateinit var remoteModeBtn: Button
    private lateinit var remoteBoostBtn: Button
    private lateinit var remoteNatVal: TextView
    private lateinit var remoteNatDetail: TextView
    private lateinit var remoteNatBtn: Button
    private lateinit var remoteLatencyVal: TextView
    private lateinit var remoteDownVal: TextView
    private lateinit var remoteFilterUdpBtn: Button
    private lateinit var remoteFilterAllBtn: Button
    private lateinit var remoteTestSpeedBtn: Button
    private lateinit var remoteNodeListWrap: LinearLayout

    companion object {
        private const val TAB_PROXY = "proxy"
        private const val TAB_REMOTE = "remote"
        private const val PROXY_PORT = 17891
    }

    private object P {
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

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        WindowCompat.getInsetsController(window, window.decorView).apply {
            isAppearanceLightStatusBars = true
            isAppearanceLightNavigationBars = true
        }

        rootLayout = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setBackgroundColor(Color.parseColor(P.BG))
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
        val companionBadge = TextView(this).apply {
            text = "Switch 伴侣"
            textSize = 11f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.TEXT_SEC))
            background = roundedSurface(P.WELL, null, 999f, 0)
            setPadding(dp(11), dp(5), dp(11), dp(5))
        }
        header.addView(logoWrap, LinearLayout.LayoutParams(dp(38), dp(38)).apply { rightMargin = dp(10) })
        header.addView(brandTitle, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        header.addView(companionBadge)
        rootLayout.addView(header)

        // 2-Tab Segmented Switcher (Proxy first, remembered across launches)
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

        proxyScroll = buildProxyTab()
        remoteScroll = buildRemoteTab()
        rootLayout.addView(proxyScroll, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f))
        rootLayout.addView(remoteScroll, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f))

        setContentView(rootLayout)
        loadSavedPrefs()

        // Restore last active tab (default: "proxy")
        val savedTab = prefs.getString("last_tab", TAB_PROXY) ?: TAB_PROXY
        switchTab(if (savedTab == TAB_REMOTE) TAB_REMOTE else TAB_PROXY, save = false)
        refreshProxyUI()
        updateRemoteHeader()
    }

    override fun onResume() {
        super.onResume()
        refreshProxyUI()
        if (activeTab == TAB_REMOTE) {
            startRemotePolling()
        }
    }

    override fun onPause() {
        super.onPause()
        stopRemotePolling()
    }

    // ===== Tab 0: Standalone Phone Proxy (eShop / Just Dance) =====
    private fun buildProxyTab(): ScrollView {
        val scroll = ScrollView(this).apply {
            isVerticalScrollBarEnabled = false
        }
        val content = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(0, 0, 0, dp(24))
        }

        // Obsidian Proxy Hero Deck
        val deck = makeObsidianDeck()
        val deckTop = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(0, 0, 0, dp(14))
        }
        val deckTitle = TextView(this).apply {
            text = "免电脑 · 手机本地代理"
            textSize = 15f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.WHITE)
        }
        proxyBadgePill = TextView(this).apply {
            text = "未启动"
            textSize = 11f
            typeface = Typeface.DEFAULT_BOLD
            setPadding(dp(10), dp(4), dp(10), dp(4))
        }
        deckTop.addView(deckTitle, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        deckTop.addView(proxyBadgePill)
        deck.addView(deckTop)

        // Big legible 2-col Switch Proxy readout
        val specWell = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            isBaselineAligned = false
            background = roundedSurface(P.CABIN_WELL, P.CABIN_BORDER, 16f, 1)
            setPadding(dp(16), dp(14), dp(16), dp(14))
        }
        val ipCol = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        ipCol.addView(TextView(this).apply {
            text = "代理服务器"
            textSize = 11f
            setTextColor(Color.parseColor(P.CABIN_MUTED))
        })
        proxyIpVal = TextView(this).apply {
            text = "192.168.1.88"
            textSize = 20f
            typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
            setTextColor(Color.WHITE)
            setPadding(0, dp(4), 0, 0)
        }
        ipCol.addView(proxyIpVal)

        val portCol = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            gravity = Gravity.END
        }
        portCol.addView(TextView(this).apply {
            text = "端口"
            textSize = 11f
            setTextColor(Color.parseColor(P.CABIN_MUTED))
        })
        proxyPortVal = TextView(this).apply {
            text = PROXY_PORT.toString()
            textSize = 20f
            typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
            setTextColor(Color.parseColor(P.CYAN_BRIGHT))
            setPadding(0, dp(4), 0, 0)
        }
        portCol.addView(proxyPortVal)

        specWell.addView(ipCol, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1.8f))
        specWell.addView(portCol, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        deck.addView(specWell, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(14)
        })

        // Primary Cyan/Coral Action Button
        proxyToggleBtn = makeSolidButton("开启手机代理", P.CYAN, "#09131B", 52) {
            toggleLocalProxy()
        }
        deck.addView(proxyToggleBtn, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(52)).apply {
            bottomMargin = dp(14)
        })

        // Deck Footer
        val deckFoot = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(0, dp(12), 0, 0)
        }
        val divider = View(this).apply { setBackgroundColor(Color.parseColor("#14FFFFFF")) }
        deck.addView(divider, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(1)))
        val hintText = TextView(this).apply {
            text = "适合 eShop、更新下载与《舞力全开》"
            textSize = 11.5f
            setTextColor(Color.parseColor(P.CABIN_MUTED))
        }
        val guideLink = TextView(this).apply {
            text = "填写方法 →"
            textSize = 12f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.CYAN_BRIGHT))
            setPadding(dp(8), dp(2), 0, dp(2))
            setOnClickListener { showProxyGuideDialog() }
        }
        deckFoot.addView(hintText, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        deckFoot.addView(guideLink)
        deck.addView(deckFoot)

        content.addView(deck, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(14)
        })

        // White Node & Subscription Card
        val nodeCard = makeWhiteCard()
        val nodeHeader = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(0, 0, 0, dp(10))
        }
        nodeHeader.addView(TextView(this).apply {
            text = "当前出口节点"
            textSize = 14f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.TEXT))
        }, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))

        proxySubToggleBtn = TextView(this).apply {
            text = "更新订阅 ▾"
            textSize = 12f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.CYAN_INK))
            setPadding(dp(8), dp(4), dp(4), dp(4))
            setOnClickListener {
                subExpanded = !subExpanded
                applySubVisibility(true)
            }
        }
        nodeHeader.addView(proxySubToggleBtn)
        nodeCard.addView(nodeHeader)

        // Tap row to pick node via AlertDialog
        val pickerRow = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            background = rippleSurface(P.WELL, null, "#140F172A", 14f)
            setPadding(dp(14), dp(12), dp(14), dp(12))
            setOnClickListener { showProxyNodePicker() }
        }
        val pickerTextCol = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        proxyNodeNameText = TextView(this).apply {
            text = "尚未拉取节点"
            textSize = 14f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.TEXT))
            maxLines = 1
            ellipsize = TextUtils.TruncateAt.END
        }
        proxyNodeMetaText = TextView(this).apply {
            text = "在下方填入订阅链接并拉取"
            textSize = 11.5f
            setTextColor(Color.parseColor(P.MUTED))
            setPadding(0, dp(2), 0, 0)
        }
        pickerTextCol.addView(proxyNodeNameText)
        pickerTextCol.addView(proxyNodeMetaText)
        val chevron = TextView(this).apply {
            text = "切换 ›"
            textSize = 12f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.TEXT_SEC))
        }
        pickerRow.addView(pickerTextCol, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f).apply { rightMargin = dp(8) })
        pickerRow.addView(chevron)
        nodeCard.addView(pickerRow)

        // Collapsible subscription input
        proxySubBody = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(0, dp(12), 0, 0)
        }
        subUrlInput = makeEditText("订阅链接（https://...）")
        fetchBtn = makeSolidButton("拉取订阅节点", P.CABIN, "#FFFFFF", 44) { fetchSubscription() }
        proxySubBody.addView(subUrlInput, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(10)
        })
        proxySubBody.addView(fetchBtn, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(44)))
        nodeCard.addView(proxySubBody)

        content.addView(nodeCard)
        scroll.addView(content)
        return scroll
    }

    // ===== Tab 1: Pure Native Remote PC Control (Zero WebView!) =====
    private fun buildRemoteTab(): ScrollView {
        val scroll = ScrollView(this).apply {
            isVerticalScrollBarEnabled = false
        }
        val content = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(0, 0, 0, dp(24))
        }

        // Compact PC Target Bar
        val targetBar = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            background = roundedSurface(P.SURFACE, P.BORDER, 16f, 1)
            setPadding(dp(14), dp(10), dp(10), dp(10))
        }
        remoteTargetDot = View(this).apply {
            background = GradientDrawable().apply {
                shape = GradientDrawable.OVAL
                setColor(Color.parseColor("#9CA3AF"))
            }
        }
        remoteTargetTitle = TextView(this).apply {
            text = "未配置台式机"
            textSize = 13f
            typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
            setTextColor(Color.parseColor(P.TEXT))
            maxLines = 1
            ellipsize = TextUtils.TruncateAt.END
        }
        remoteConfigToggleBtn = makePillBtn("配置 ▾", P.WELL, P.TEXT_SEC) {
            remoteConfigExpanded = !remoteConfigExpanded
            applyRemoteConfigVisibility(true)
        }
        targetBar.addView(remoteTargetDot, LinearLayout.LayoutParams(dp(8), dp(8)).apply { rightMargin = dp(8) })
        targetBar.addView(remoteTargetTitle, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f).apply { rightMargin = dp(8) })
        targetBar.addView(remoteConfigToggleBtn)
        content.addView(targetBar, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(12)
        })

        // Expandable PC Connection Config Card
        remoteConfigCard = makeWhiteCard().apply { visibility = View.GONE }
        remoteConfigCard.addView(TextView(this).apply {
            text = "台式机连接与唤醒参数"
            textSize = 14f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.TEXT))
            setPadding(0, 0, 0, dp(10))
        })
        val ipRow = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL }
        pcIpInput = makeEditText("台式机 IP（例 192.168.1.50）")
        pcPortInput = makeEditText("17890")
        ipRow.addView(pcIpInput, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 2.2f).apply { rightMargin = dp(8) })
        ipRow.addView(pcPortInput, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        remoteConfigCard.addView(ipRow, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(8)
        })
        pcMacInput = makeEditText("MAC 地址（WOL 唤醒用）")
        remoteConfigCard.addView(pcMacInput, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(12)
        })
        val saveConnBtn = makeSolidButton("保存并连接台式机", P.CABIN, "#FFFFFF", 44) {
            saveRemoteConfigAndConnect()
        }
        remoteConfigCard.addView(saveConnBtn, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(44)))
        content.addView(remoteConfigCard, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(12)
        })

        // State A: Offline / Sleeping WOL Wakeup Deck
        remoteOfflineDeck = makeObsidianDeck()
        remoteOfflineDeck.addView(TextView(this).apply {
            text = "台式机离线或休眠中"
            textSize = 18f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.WHITE)
        })
        remoteOfflineHint = TextView(this).apply {
            text = "无需切换显示器信号源，一键唤醒后将自动连入控制台。"
            textSize = 12.5f
            setTextColor(Color.parseColor(P.CABIN_MUTED))
            setLineSpacing(dp(2).toFloat(), 1f)
            setPadding(0, dp(6), 0, dp(18))
        }
        remoteOfflineDeck.addView(remoteOfflineHint)
        remoteWakeBtn = makeSolidButton("一键唤醒台式机 (WOL)", P.CYAN, "#09131B", 50) { triggerWol() }
        remoteRetryBtn = makeSolidButton("立即重连", P.CABIN_WELL, "#FFFFFF", 44) { pollRemoteOnce() }
        remoteOfflineDeck.addView(remoteWakeBtn, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(50)).apply {
            bottomMargin = dp(10)
        })
        remoteOfflineDeck.addView(remoteRetryBtn, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(44)))
        content.addView(remoteOfflineDeck, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(14)
        })

        // State B: Connected Native Control Console
        remoteOnlineWrap = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            visibility = View.GONE
        }

        // B1. Obsidian Switch Gateway Deck
        val gwDeck = makeObsidianDeck()
        val gwTop = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(0, 0, 0, dp(14))
        }
        val gwNodeCol = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        val gwNodeLine = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
        }
        remoteNodeRegion = TextView(this).apply {
            text = "--"
            textSize = 10f
            typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
            setTextColor(Color.parseColor("#E2E8F0"))
            background = roundedSurface("#1FFFFFFF", null, 6f, 0)
            setPadding(dp(6), dp(2), dp(6), dp(2))
        }
        remoteNodeName = TextView(this).apply {
            text = "未选择节点"
            textSize = 15f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.WHITE)
            maxLines = 1
            ellipsize = TextUtils.TruncateAt.END
        }
        gwNodeLine.addView(remoteNodeRegion, LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply { rightMargin = dp(7) })
        gwNodeLine.addView(remoteNodeName, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        remoteNodeProto = TextView(this).apply {
            text = "UDP 联机透明网关"
            textSize = 11.5f
            setTextColor(Color.parseColor(P.CABIN_MUTED))
            setPadding(0, dp(3), 0, 0)
        }
        gwNodeCol.addView(gwNodeLine)
        gwNodeCol.addView(remoteNodeProto)

        remoteModeBtn = makePillBtn("仅 Switch", "#24FFFFFF", "#FFFFFF") { toggleRemoteMode() }
        gwTop.addView(gwNodeCol, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f).apply { rightMargin = dp(8) })
        gwTop.addView(remoteModeBtn)
        gwDeck.addView(gwTop)

        remoteBoostBtn = makeSolidButton("开启 Switch 加速", P.CYAN, "#09131B", 54) { toggleRemoteBoost() }
        gwDeck.addView(remoteBoostBtn, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(54)).apply {
            bottomMargin = dp(14)
        })

        // Big-typography NAT + Telemetry row (No sparkline!)
        val telRow = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            isBaselineAligned = false
        }
        val natWell = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            background = roundedSurface(P.CABIN_WELL, P.CABIN_BORDER, 15f, 1)
            setPadding(dp(12), dp(10), dp(12), dp(10))
        }
        val natTopLine = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
        }
        natTopLine.addView(TextView(this).apply {
            text = "NAT 等级"
            textSize = 10.5f
            setTextColor(Color.parseColor(P.CABIN_MUTED))
        }, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        remoteNatBtn = makePillBtn("测 NAT", "#1FFFFFFF", "#FFFFFF") { triggerRemoteNat() }
        natTopLine.addView(remoteNatBtn)
        natWell.addView(natTopLine)

        remoteNatVal = TextView(this).apply {
            text = "未检测"
            textSize = 22f
            typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
            setTextColor(Color.WHITE)
            setPadding(0, dp(2), 0, 0)
        }
        remoteNatDetail = TextView(this).apply {
            text = "开启加速后可检测"
            textSize = 10.5f
            setTextColor(Color.parseColor(P.CABIN_MUTED))
            maxLines = 1
            ellipsize = TextUtils.TruncateAt.END
        }
        natWell.addView(remoteNatVal)
        natWell.addView(remoteNatDetail)

        val statsCol = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        val latWell = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            background = roundedSurface(P.CABIN_WELL, P.CABIN_BORDER, 12f, 1)
            setPadding(dp(10), dp(7), dp(10), dp(7))
        }
        latWell.addView(TextView(this).apply {
            text = "延迟"
            textSize = 10f
            setTextColor(Color.parseColor(P.CABIN_MUTED))
        })
        remoteLatencyVal = TextView(this).apply {
            text = "-- ms"
            textSize = 14f
            typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
            setTextColor(Color.WHITE)
        }
        latWell.addView(remoteLatencyVal)

        val downWell = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            background = roundedSurface(P.CABIN_WELL, P.CABIN_BORDER, 12f, 1)
            setPadding(dp(10), dp(7), dp(10), dp(7))
        }
        downWell.addView(TextView(this).apply {
            text = "下载"
            textSize = 10f
            setTextColor(Color.parseColor(P.CABIN_MUTED))
        })
        remoteDownVal = TextView(this).apply {
            text = "0 B/s"
            textSize = 14f
            typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
            setTextColor(Color.parseColor(P.CYAN_BRIGHT))
        }
        downWell.addView(remoteDownVal)

        statsCol.addView(latWell, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f).apply { bottomMargin = dp(6) })
        statsCol.addView(downWell, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f))

        telRow.addView(natWell, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MATCH_PARENT, 1.45f).apply { rightMargin = dp(8) })
        telRow.addView(statsCol, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        gwDeck.addView(telRow)

        remoteOnlineWrap.addView(gwDeck, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(14)
        })

        // B2. Quick Node List Card
        val nodeListCard = makeWhiteCard()
        val nlHead = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(0, 0, 0, dp(10))
        }
        nlHead.addView(TextView(this).apply {
            text = "节点列表"
            textSize = 14f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.TEXT))
        }, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        remoteFilterUdpBtn = makePillBtn("UDP", P.CYAN_SOFT, P.CYAN_INK) {
            remoteFilterGaming = true
            renderRemoteNodes()
        }
        remoteFilterAllBtn = makePillBtn("全部", P.WELL, P.TEXT_SEC) {
            remoteFilterGaming = false
            renderRemoteNodes()
        }
        remoteTestSpeedBtn = makePillBtn("测速", P.WELL, P.TEXT) { testAllRemoteNodes() }
        nlHead.addView(remoteFilterUdpBtn, LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply { rightMargin = dp(5) })
        nlHead.addView(remoteFilterAllBtn, LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply { rightMargin = dp(6) })
        nlHead.addView(remoteTestSpeedBtn)
        nodeListCard.addView(nlHead)

        remoteNodeListWrap = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        nodeListCard.addView(remoteNodeListWrap)
        remoteOnlineWrap.addView(nodeListCard, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(14)
        })

        // B3. Remote PC Power Dock
        val powerCard = makeWhiteCard()
        val pHead = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(0, 0, 0, dp(10))
        }
        pHead.addView(TextView(this).apply {
            text = "台式机远程电源"
            textSize = 14f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.TEXT))
        }, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        pHead.addView(TextView(this).apply {
            text = "免切屏操控"
            textSize = 11f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.CORAL_INK))
            background = roundedSurface(P.CORAL_SOFT, null, 999f, 0)
            setPadding(dp(9), dp(3), dp(9), dp(3))
        })
        powerCard.addView(pHead)

        val pRow = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            isBaselineAligned = false
        }
        val sleepBtn = makeSolidButton("立即休眠", P.WELL, P.TEXT, 42) {
            confirmPower("立即休眠", "台式机将进入睡眠并断开连接；之后可通过 WOL 一键唤醒。", "sleep")
        }
        val shutdownBtn = makeSolidButton("60秒关机", P.CORAL_SOFT, P.CORAL_INK, 42) {
            confirmPower("60 秒后关机", "将开始 60 秒倒计时关机；倒计时内可点击「取消关机」撤回。", "shutdown")
        }
        val cancelBtn = makeSolidButton("取消关机", P.WELL, P.TEXT, 42) {
            sendPowerAction("cancel-shutdown", "已取消定时关机")
        }
        pRow.addView(sleepBtn, LinearLayout.LayoutParams(0, dp(42), 1f).apply { rightMargin = dp(7) })
        pRow.addView(shutdownBtn, LinearLayout.LayoutParams(0, dp(42), 1f).apply { rightMargin = dp(7) })
        pRow.addView(cancelBtn, LinearLayout.LayoutParams(0, dp(42), 1f))
        powerCard.addView(pRow)
        remoteOnlineWrap.addView(powerCard)

        content.addView(remoteOnlineWrap)
        scroll.addView(content)
        return scroll
    }

    // ===== Tab Switching =====
    private fun switchTab(tab: String, save: Boolean = true) {
        activeTab = tab
        if (save) prefs.edit().putString("last_tab", tab).apply()

        val isProxy = tab == TAB_PROXY
        proxyScroll.visibility = if (isProxy) View.VISIBLE else View.GONE
        remoteScroll.visibility = if (isProxy) View.GONE else View.VISIBLE
        styleTabButton(tabProxyBtn, isProxy)
        styleTabButton(tabRemoteBtn, !isProxy)

        if (isProxy) {
            stopRemotePolling()
            refreshProxyUI()
        } else {
            updateRemoteHeader()
            startRemotePolling()
        }
    }

    // ===== Local Phone Proxy Logic =====
    private fun refreshProxyUI() {
        val ip = detectWifiIpv4() ?: "未连接 Wi-Fi"
        proxyIpVal.text = ip
        proxyPortVal.text = PROXY_PORT.toString()

        val running = ProxyService.isRunning
        if (running) {
            proxyBadgePill.text = "● 运行中"
            proxyBadgePill.setTextColor(Color.parseColor("#34E0A1"))
            proxyBadgePill.background = roundedSurface("#2210D088", null, 999f, 0)
            proxyToggleBtn.text = "停止手机代理"
            proxyToggleBtn.setTextColor(Color.WHITE)
            proxyToggleBtn.background = rippleSurface(P.CORAL, null, "#33FFFFFF", 16f)
        } else {
            proxyBadgePill.text = "未启动"
            proxyBadgePill.setTextColor(Color.parseColor(P.CABIN_MUTED))
            proxyBadgePill.background = roundedSurface("#14FFFFFF", null, 999f, 0)
            proxyToggleBtn.text = "开启手机代理"
            proxyToggleBtn.setTextColor(Color.parseColor("#09131B"))
            proxyToggleBtn.background = rippleSurface(P.CYAN, null, "#33FFFFFF", 16f)
        }

        val cur = parsedNodes.firstOrNull { it.tag == selectedProxyTag } ?: parsedNodes.firstOrNull()
        if (cur != null) {
            selectedProxyTag = cur.tag
            proxyNodeNameText.text = cur.tag
            proxyNodeMetaText.text = "${cur.type.uppercase()} · 共 ${parsedNodes.size} 个可用节点"
        } else {
            proxyNodeNameText.text = "尚未拉取节点"
            proxyNodeMetaText.text = "在下方填入订阅链接并拉取"
        }
        applySubVisibility(false)
    }

    private fun applySubVisibility(animate: Boolean) {
        if (animate) TransitionManager.beginDelayedTransition(rootLayout, AutoTransition().setDuration(180))
        proxySubBody.visibility = if (subExpanded) View.VISIBLE else View.GONE
        proxySubToggleBtn.text = if (subExpanded) "收起 ▴" else "更新订阅 ▾"
    }

    private fun showProxyGuideDialog() {
        AlertDialog.Builder(this)
            .setTitle("Switch 填写代理方法")
            .setMessage(
                "1. 打开 Switch「系统设置 → 互联网 → 互联网设置」\n" +
                    "2. 选择当前 Wi-Fi →「更改设置」→「代理服务器」改为「开启」\n" +
                    "3. 服务器填入 ${proxyIpVal.text}，端口填入 $PROXY_PORT，保存即可\n\n" +
                    "提示：适合 eShop、游戏更新下载与《舞力全开》；玩《马车》《怪猎》联机请切到「遥控电脑」开启透明网关。"
            )
            .setPositiveButton("知道了", null)
            .show()
    }

    private fun showProxyNodePicker() {
        if (parsedNodes.isEmpty()) {
            subExpanded = true
            applySubVisibility(true)
            toast("请先拉取订阅节点")
            return
        }
        val labels = parsedNodes.map { "${it.tag}  (${it.type.uppercase()})" }.toTypedArray()
        val checked = parsedNodes.indexOfFirst { it.tag == selectedProxyTag }.coerceAtLeast(0)
        AlertDialog.Builder(this)
            .setTitle("选择代理节点")
            .setSingleChoiceItems(labels, checked) { dialog, which ->
                selectedProxyTag = parsedNodes[which].tag
                prefs.edit().putString("proxy_node_tag", selectedProxyTag).apply()
                refreshProxyUI()
                dialog.dismiss()
            }
            .setNegativeButton("取消", null)
            .show()
    }

    private fun fetchSubscription() {
        val url = subUrlInput.text.toString().trim()
        if (url.isBlank()) {
            toast("请先输入订阅链接")
            return
        }
        prefs.edit().putString("sub_url", url).apply()
        fetchBtn.isEnabled = false
        fetchBtn.text = "正在拉取…"
        lifecycleScope.launch {
            val res = withContext(Dispatchers.IO) { runCatching { SubClient.fetchNodes(url) } }
            fetchBtn.isEnabled = true
            fetchBtn.text = "拉取订阅节点"
            res.onSuccess { nodes ->
                parsedNodes = nodes
                if (nodes.none { it.tag == selectedProxyTag }) {
                    selectedProxyTag = nodes.first().tag
                }
                prefs.edit().putString("proxy_node_tag", selectedProxyTag).apply()
                subExpanded = false
                refreshProxyUI()
                toast("已拉取 ${nodes.size} 个节点")
            }.onFailure {
                toast(it.message ?: "拉取订阅失败")
            }
        }
    }

    private fun toggleLocalProxy() {
        if (ProxyService.isRunning) {
            startService(Intent(this, ProxyService::class.java).apply { action = ProxyService.ACTION_STOP })
            lifecycleScope.launch {
                delay(350)
                refreshProxyUI()
            }
            toast("已停止手机代理")
            return
        }
        if (parsedNodes.isEmpty()) {
            subExpanded = true
            applySubVisibility(true)
            toast("请先拉取订阅节点")
            return
        }
        val tag = selectedProxyTag.ifBlank { parsedNodes.first().tag }
        val cfgJson = SubClient.buildMixedProxyConfig(parsedNodes, tag, PROXY_PORT)
        val cfgFile = File(filesDir, "phone-proxy.json")
        cfgFile.writeText(cfgJson, Charsets.UTF_8)

        val intent = Intent(this, ProxyService::class.java).apply {
            action = ProxyService.ACTION_START
            putExtra(ProxyService.EXTRA_CONFIG_PATH, cfgFile.absolutePath)
            putExtra(ProxyService.EXTRA_NODE_TAG, tag)
        }
        ContextCompat.startForegroundService(this, intent)
        lifecycleScope.launch {
            delay(500)
            refreshProxyUI()
            ProxyService.lastError?.let { toast(it) }
        }
        toast("手机代理已启动 (:$PROXY_PORT)")
    }

    // ===== Pure Native Remote PC Control Logic =====
    private fun currentHost(): String = prefs.getString("pc_ip", "").orEmpty().trim()
    private fun currentPort(): Int = prefs.getString("pc_port", "17890")?.toIntOrNull() ?: 17890
    private fun currentMac(): String = prefs.getString("pc_mac", "").orEmpty().trim()

    private fun updateRemoteHeader() {
        val host = currentHost()
        val port = currentPort()
        remoteTargetTitle.text = if (host.isNotBlank()) "$host:$port" else "未配置台式机 IP"
        remoteTargetDot.background = GradientDrawable().apply {
            shape = GradientDrawable.OVAL
            setColor(Color.parseColor(if (remoteOnline) P.MINT else "#9CA3AF"))
        }
        if (host.isBlank()) {
            remoteConfigExpanded = true
        }
        applyRemoteConfigVisibility(false)
    }

    private fun applyRemoteConfigVisibility(animate: Boolean) {
        if (animate) TransitionManager.beginDelayedTransition(rootLayout, AutoTransition().setDuration(180))
        remoteConfigCard.visibility = if (remoteConfigExpanded) View.VISIBLE else View.GONE
        remoteConfigToggleBtn.text = if (remoteConfigExpanded) "收起 ▴" else "配置 ▾"
    }

    private fun saveRemoteConfigAndConnect() {
        val ip = pcIpInput.text.toString().trim()
        val port = pcPortInput.text.toString().trim().ifBlank { "17890" }
        val mac = pcMacInput.text.toString().trim()
        if (ip.isBlank()) {
            toast("请填写台式机局域网 IP")
            return
        }
        prefs.edit()
            .putString("pc_ip", ip)
            .putString("pc_port", port)
            .putString("pc_mac", mac)
            .apply()
        remoteConfigExpanded = false
        applyRemoteConfigVisibility(true)
        updateRemoteHeader()
        pollRemoteOnce()
    }

    private fun startRemotePolling() {
        stopRemotePolling()
        pollingJob = lifecycleScope.launch {
            while (isActive) {
                pollRemoteOnce()
                delay(2500)
            }
        }
    }

    private fun stopRemotePolling() {
        pollingJob?.cancel()
        pollingJob = null
        wakePollJob?.cancel()
        wakePollJob = null
    }

    private fun pollRemoteOnce() {
        val host = currentHost()
        val port = currentPort()
        if (host.isBlank()) {
            setRemoteOnline(false)
            return
        }
        lifecycleScope.launch {
            val res = withContext(Dispatchers.IO) { runCatching { RemoteClient.fetchStatus(host, port) } }
            res.onSuccess { st ->
                remoteStatus = st
                setRemoteOnline(true)
                renderRemoteState(st)
            }.onFailure {
                setRemoteOnline(false)
            }
        }
    }

    private fun setRemoteOnline(online: Boolean) {
        if (remoteOnline == online && (remoteOfflineDeck.visibility == if (online) View.GONE else View.VISIBLE)) return
        remoteOnline = online
        remoteOfflineDeck.visibility = if (online) View.GONE else View.VISIBLE
        remoteOnlineWrap.visibility = if (online) View.VISIBLE else View.GONE
        remoteTargetDot.background = GradientDrawable().apply {
            shape = GradientDrawable.OVAL
            setColor(Color.parseColor(if (online) P.MINT else "#9CA3AF"))
        }
        if (online) {
            wakePollJob?.cancel()
            wakePollJob = null
        }
    }

    private fun triggerWol() {
        val mac = currentMac()
        val host = currentHost()
        if (mac.isBlank()) {
            remoteConfigExpanded = true
            applyRemoteConfigVisibility(true)
            toast("请先填写台式机 MAC 地址")
            return
        }
        lifecycleScope.launch {
            val res = withContext(Dispatchers.IO) { runCatching { WolSender.sendMagicPacket(mac, host) } }
            res.onSuccess {
                remoteOfflineHint.text = "已发送 WOL 唤醒包，正在等待台式机上线…"
                toast("已发送 WOL 唤醒指令")
                wakePollJob?.cancel()
                wakePollJob = lifecycleScope.launch {
                    repeat(20) {
                        delay(1500)
                        if (remoteOnline) return@launch
                        pollRemoteOnce()
                    }
                }
            }.onFailure {
                toast(it.message ?: "发送 WOL 失败")
            }
        }
    }

    private fun renderRemoteState(st: RemoteStatus) {
        val cur = st.nodes.firstOrNull { it.tag == st.selectedTag }
        if (cur != null) {
            remoteNodeRegion.text = regionCode(cur.region)
            remoteNodeName.text = cur.tag
            val meta = mutableListOf(cur.type.uppercase())
            if (cur.supportsUdp) meta.add("UDP 联机")
            remoteNodeProto.text = meta.joinToString(" · ")
        } else {
            remoteNodeRegion.text = "--"
            remoteNodeName.text = "未选择节点"
            remoteNodeProto.text = "请在下方节点列表中选择"
        }

        val isConsoleOnly = st.mode != "global_rule"
        remoteModeBtn.text = if (isConsoleOnly) "仅 Switch" else "全局"

        if (st.running) {
            remoteBoostBtn.text = "加速运行中 · 点击停止"
            remoteBoostBtn.setTextColor(Color.WHITE)
            remoteBoostBtn.background = rippleSurface(P.MINT_SOLID, null, "#33FFFFFF", 16f)
        } else {
            remoteBoostBtn.text = "开启 Switch 加速"
            remoteBoostBtn.setTextColor(Color.parseColor("#09131B"))
            remoteBoostBtn.background = rippleSurface(P.CYAN, null, "#33FFFFFF", 16f)
        }

        val nat = st.nat
        if (nat != null) {
            remoteNatVal.text = nat.natType
            remoteNatDetail.text = nat.detail.ifBlank { nat.label }
            val natColor = when (nat.natType) {
                "NAT A", "NAT B" -> "#34E0A1"
                "NAT C", "NAT D" -> "#FBBF24"
                else -> "#FF6B78"
            }
            remoteNatVal.setTextColor(Color.parseColor(natColor))
        } else {
            remoteNatVal.text = "未检测"
            remoteNatVal.setTextColor(Color.WHITE)
            remoteNatDetail.text = if (st.running) "点击右上「测 NAT」" else "开启加速后可检测"
        }

        val selDelay = cur?.let { remoteDelays[it.tag] }
        remoteLatencyVal.text = when {
            selDelay != null && selDelay >= 0 -> "$selDelay ms"
            selDelay == -1 -> "超时"
            nat != null && nat.rttMs > 0 -> "${nat.rttMs} ms"
            else -> "-- ms"
        }
        remoteDownVal.text = formatSpeed(st.downBps)

        renderRemoteNodes()
    }

    private fun renderRemoteNodes() {
        val st = remoteStatus ?: return
        styleFilterPill(remoteFilterUdpBtn, remoteFilterGaming)
        styleFilterPill(remoteFilterAllBtn, !remoteFilterGaming)

        val list = if (remoteFilterGaming) {
            st.nodes.filter { it.supportsUdp || it.category == "gaming" }
        } else {
            st.nodes
        }

        remoteNodeListWrap.removeAllViews()
        if (list.isEmpty()) {
            remoteNodeListWrap.addView(TextView(this).apply {
                text = if (st.nodes.isEmpty()) "电脑端暂无节点，请先在电脑设置中更新订阅" else "当前筛选下无节点"
                textSize = 12.5f
                setTextColor(Color.parseColor(P.MUTED))
                gravity = Gravity.CENTER
                setPadding(dp(12), dp(20), dp(12), dp(20))
            })
            return
        }

        list.forEachIndexed { idx, node ->
            val selected = node.tag == st.selectedTag
            val row = LinearLayout(this).apply {
                orientation = LinearLayout.HORIZONTAL
                gravity = Gravity.CENTER_VERTICAL
                background = rippleSurface(
                    if (selected) P.CYAN_SOFT else "#F7F6F3",
                    if (selected) P.CYAN else null,
                    "#140F172A",
                    14f
                )
                setPadding(dp(12), dp(11), dp(12), dp(11))
                setOnClickListener { selectRemoteNode(node.tag) }
            }
            val badge = TextView(this).apply {
                text = regionCode(node.region)
                textSize = 10f
                typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
                setTextColor(if (selected) Color.WHITE else Color.parseColor(P.TEXT_SEC))
                background = roundedSurface(if (selected) P.CYAN else P.WELL, null, 7f, 0)
                setPadding(dp(7), dp(3), dp(7), dp(3))
            }
            val infoCol = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
            infoCol.addView(TextView(this).apply {
                text = node.tag
                textSize = 13.5f
                typeface = Typeface.DEFAULT_BOLD
                setTextColor(Color.parseColor(P.TEXT))
                maxLines = 1
                ellipsize = TextUtils.TruncateAt.END
            })
            val subParts = mutableListOf(node.type.uppercase())
            node.tags.take(2).forEach { subParts.add(it) }
            infoCol.addView(TextView(this).apply {
                text = subParts.joinToString(" · ")
                textSize = 11f
                setTextColor(Color.parseColor(if (selected) P.CYAN_INK else P.MUTED))
                maxLines = 1
                ellipsize = TextUtils.TruncateAt.END
            })

            val d = remoteDelays[node.tag]
            val latText = TextView(this).apply {
                text = when {
                    d == null -> "--"
                    d < 0 -> "超时"
                    else -> "${d}ms"
                }
                textSize = 12f
                typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
                setTextColor(
                    Color.parseColor(
                        when {
                            d == null -> P.MUTED
                            d < 0 -> P.CORAL_INK
                            d < 80 -> P.MINT_INK
                            d < 160 -> "#B45309"
                            else -> P.CORAL_INK
                        }
                    )
                )
            }
            row.addView(badge, LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply { rightMargin = dp(10) })
            row.addView(infoCol, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f).apply { rightMargin = dp(8) })
            row.addView(latText)

            remoteNodeListWrap.addView(
                row,
                LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
                    if (idx < list.lastIndex) bottomMargin = dp(7)
                }
            )
        }
    }

    private fun toggleRemoteBoost() {
        val st = remoteStatus ?: return
        if (isBusyAction) return
        isBusyAction = true
        remoteBoostBtn.isEnabled = false
        val host = currentHost()
        val port = currentPort()
        lifecycleScope.launch {
            val res = withContext(Dispatchers.IO) {
                runCatching {
                    if (st.running) RemoteClient.stopBoost(host, port) else RemoteClient.startBoost(host, port)
                }
            }
            isBusyAction = false
            remoteBoostBtn.isEnabled = true
            res.onSuccess {
                remoteStatus = it
                renderRemoteState(it)
                toast(if (it.running) "已开启 Switch 加速" else "已停止加速")
            }.onFailure {
                toast(it.message ?: "操作失败")
            }
        }
    }

    private fun toggleRemoteMode() {
        val st = remoteStatus ?: return
        val nextMode = if (st.mode == "global_rule") "console_only" else "global_rule"
        val host = currentHost()
        val port = currentPort()
        lifecycleScope.launch {
            val res = withContext(Dispatchers.IO) { runCatching { RemoteClient.setMode(host, port, nextMode) } }
            res.onSuccess {
                remoteStatus = it
                renderRemoteState(it)
                toast(if (nextMode == "console_only") "已切为仅 Switch 分流" else "已切为全局规则")
            }.onFailure { toast(it.message ?: "切换失败") }
        }
    }

    private fun selectRemoteNode(tag: String) {
        val host = currentHost()
        val port = currentPort()
        lifecycleScope.launch {
            val res = withContext(Dispatchers.IO) { runCatching { RemoteClient.selectNode(host, port, tag) } }
            res.onSuccess {
                remoteStatus = it
                renderRemoteState(it)
                toast("已切换：$tag")
            }.onFailure { toast(it.message ?: "切换节点失败") }
        }
    }

    private fun triggerRemoteNat() {
        val st = remoteStatus ?: return
        if (!st.running) {
            toast("请先开启加速后再测 NAT")
            return
        }
        remoteNatBtn.isEnabled = false
        remoteNatBtn.text = "检测中…"
        val host = currentHost()
        val port = currentPort()
        lifecycleScope.launch {
            val res = withContext(Dispatchers.IO) { runCatching { RemoteClient.testNat(host, port) } }
            remoteNatBtn.isEnabled = true
            remoteNatBtn.text = "测 NAT"
            res.onSuccess {
                remoteStatus = it
                renderRemoteState(it)
                toast("NAT 检测完成：${it.nat?.natType ?: "未知"}")
            }.onFailure { toast(it.message ?: "测 NAT 失败") }
        }
    }

    private fun testAllRemoteNodes() {
        val st = remoteStatus ?: return
        if (!st.running) {
            toast("请先开启加速后再测速")
            return
        }
        val targets = if (remoteFilterGaming) st.nodes.filter { it.supportsUdp || it.category == "gaming" } else st.nodes
        if (targets.isEmpty()) return
        remoteTestSpeedBtn.isEnabled = false
        remoteTestSpeedBtn.text = "测速中…"
        val host = currentHost()
        val port = currentPort()
        lifecycleScope.launch {
            targets.forEach { n ->
                val d = withContext(Dispatchers.IO) {
                    runCatching { RemoteClient.testDelay(host, port, n.tag) }.getOrDefault(-1)
                }
                remoteDelays[n.tag] = d
                renderRemoteNodes()
            }
            remoteTestSpeedBtn.isEnabled = true
            remoteTestSpeedBtn.text = "测速"
            toast("已完成 ${targets.size} 个节点测速")
        }
    }

    private fun confirmPower(title: String, msg: String, action: String) {
        AlertDialog.Builder(this)
            .setTitle(title)
            .setMessage(msg)
            .setNegativeButton("取消", null)
            .setPositiveButton("确认") { _, _ ->
                sendPowerAction(action, "已发送指令：$title")
            }
            .show()
    }

    private fun sendPowerAction(action: String, okToast: String) {
        val host = currentHost()
        val port = currentPort()
        lifecycleScope.launch {
            val res = withContext(Dispatchers.IO) { runCatching { RemoteClient.sendPower(host, port, action) } }
            res.onSuccess { toast(okToast) }
                .onFailure { toast(it.message ?: "电源指令发送失败") }
        }
    }

    // ===== Persistence & Helpers =====
    private fun loadSavedPrefs() {
        pcIpInput.setText(prefs.getString("pc_ip", ""))
        pcPortInput.setText(prefs.getString("pc_port", "17890"))
        pcMacInput.setText(prefs.getString("pc_mac", ""))
        subUrlInput.setText(prefs.getString("sub_url", ""))
        selectedProxyTag = prefs.getString("proxy_node_tag", "").orEmpty()
    }

    private fun detectWifiIpv4(): String? {
        return runCatching {
            val cm = getSystemService(Context.CONNECTIVITY_SERVICE) as ConnectivityManager
            val lp: LinkProperties? = cm.getLinkProperties(cm.activeNetwork)
            lp?.linkAddresses
                ?.map { it.address }
                ?.firstOrNull { it is Inet4Address && !it.isLoopbackAddress }
                ?.hostAddress
        }.getOrNull()
    }

    private fun regionCode(region: String): String {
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

    private fun formatSpeed(bps: Long): String {
        if (bps <= 0L) return "0 B/s"
        if (bps < 1024L) return "$bps B/s"
        if (bps < 1024L * 1024L) return String.format("%.1f KB/s", bps / 1024.0)
        return String.format("%.2f MB/s", bps / (1024.0 * 1024.0))
    }

    private fun copyToClipboard(label: String, value: String) {
        val cm = getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
        cm.setPrimaryClip(ClipData.newPlainText(label, value))
        toast("已复制：$value")
    }

    // ===== UI Factory Helpers =====
    private class WinkLogoView(context: Context) : View(context) {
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

    private fun makeObsidianDeck(): LinearLayout {
        return LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            background = roundedSurface(P.CABIN, null, 22f, 0)
            elevation = dp(4).toFloat()
            setPadding(dp(18), dp(12), dp(18), dp(16))

            // Signature Joy-Con Twin-Color Rail
            val rail = LinearLayout(this@MainActivity).apply {
                orientation = LinearLayout.HORIZONTAL
            }
            val left = View(this@MainActivity).apply { background = roundedSurface(P.CYAN_BRIGHT, null, 999f, 0) }
            val right = View(this@MainActivity).apply { background = roundedSurface(P.CORAL, null, 999f, 0) }
            rail.addView(left, LinearLayout.LayoutParams(0, dp(4), 1f).apply { rightMargin = dp(6) })
            rail.addView(right, LinearLayout.LayoutParams(0, dp(4), 1f))
            addView(rail, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(4)).apply {
                bottomMargin = dp(14)
            })
        }
    }

    private fun makeWhiteCard(): LinearLayout {
        return LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            background = roundedSurface(P.SURFACE, P.BORDER, 20f, 1)
            elevation = dp(1).toFloat()
            setPadding(dp(16), dp(16), dp(16), dp(16))
        }
    }

    private fun roundedSurface(fillHex: String, strokeHex: String?, radiusDp: Float, strokeDp: Int): GradientDrawable {
        return GradientDrawable().apply {
            shape = GradientDrawable.RECTANGLE
            cornerRadius = radiusDp * resources.displayMetrics.density
            setColor(Color.parseColor(fillHex))
            if (strokeHex != null && strokeDp > 0) {
                setStroke(dp(strokeDp), Color.parseColor(strokeHex))
            }
        }
    }

    private fun rippleSurface(fillHex: String, strokeHex: String?, rippleHex: String, radiusDp: Float): RippleDrawable {
        val content = roundedSurface(fillHex, strokeHex, radiusDp, if (strokeHex != null) 1 else 0)
        val mask = roundedSurface("#FFFFFF", null, radiusDp, 0)
        return RippleDrawable(ColorStateList.valueOf(Color.parseColor(rippleHex)), content, mask)
    }

    private fun makeTabButton(label: String, onClick: () -> Unit): Button = Button(this).apply {
        text = label
        textSize = 13f
        typeface = Typeface.DEFAULT_BOLD
        isAllCaps = false
        minHeight = 0
        minimumHeight = 0
        setPadding(dp(8), dp(10), dp(8), dp(10))
        stateListAnimator = null
        setOnClickListener { onClick() }
    }

    private fun styleTabButton(btn: Button, active: Boolean) {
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

    private fun makeSolidButton(label: String, fillHex: String, textHex: String, heightDp: Int, onClick: () -> Unit): Button {
        return Button(this).apply {
            text = label
            textSize = 14f
            typeface = Typeface.DEFAULT_BOLD
            isAllCaps = false
            minHeight = 0
            minimumHeight = 0
            setTextColor(Color.parseColor(textHex))
            background = rippleSurface(fillHex, null, "#28FFFFFF", 16f)
            stateListAnimator = null
            setOnClickListener { onClick() }
        }
    }

    private fun makePillBtn(label: String, fillHex: String, textHex: String, onClick: () -> Unit): Button {
        return Button(this).apply {
            text = label
            textSize = 11.5f
            typeface = Typeface.DEFAULT_BOLD
            isAllCaps = false
            minHeight = 0
            minimumHeight = 0
            minWidth = 0
            minimumWidth = 0
            setPadding(dp(10), dp(5), dp(10), dp(5))
            setTextColor(Color.parseColor(textHex))
            background = rippleSurface(fillHex, null, "#18FFFFFF", 999f)
            stateListAnimator = null
            setOnClickListener { onClick() }
        }
    }

    private fun styleFilterPill(btn: Button, active: Boolean) {
        btn.setTextColor(Color.parseColor(if (active) P.CYAN_INK else P.TEXT_SEC))
        btn.background = rippleSurface(if (active) P.CYAN_SOFT else P.WELL, null, "#140F172A", 999f)
    }

    private fun makeEditText(hintStr: String): EditText = EditText(this).apply {
        hint = hintStr
        textSize = 13f
        isSingleLine = true
        setTextColor(Color.parseColor(P.TEXT))
        setHintTextColor(Color.parseColor(P.MUTED))
        background = roundedSurface(P.WELL, null, 12f, 0)
        setPadding(dp(13), dp(11), dp(13), dp(11))
    }

    private fun toast(msg: String) {
        Toast.makeText(this, msg, Toast.LENGTH_SHORT).show()
    }

    private fun dp(v: Int): Int = (v * resources.displayMetrics.density).toInt()
}
