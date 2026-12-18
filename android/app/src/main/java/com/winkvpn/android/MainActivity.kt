package com.winkvpn.android

import android.annotation.SuppressLint
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.content.res.ColorStateList
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.net.ConnectivityManager
import android.net.LinkProperties
import android.os.Bundle
import android.transition.AutoTransition
import android.transition.TransitionManager
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.webkit.WebResourceRequest
import android.webkit.WebSettings
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.ArrayAdapter
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.Spinner
import android.widget.TextView
import android.widget.Toast
import androidx.appcompat.app.AppCompatActivity
import androidx.core.content.ContextCompat
import androidx.lifecycle.lifecycleScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import java.net.HttpURLConnection
import java.net.Inet4Address
import java.net.URL

class MainActivity : AppCompatActivity() {

    private val prefs by lazy { getSharedPreferences("winkvpn", Context.MODE_PRIVATE) }
    private var parsedNodes: List<SubNode> = emptyList()
    private var remotePanelExpanded = true

    private lateinit var rootLayout: LinearLayout
    private lateinit var remoteContainer: LinearLayout
    private lateinit var proxyContainer: ScrollView
    private lateinit var tabRemoteBtn: Button
    private lateinit var tabProxyBtn: Button

    private lateinit var remoteCollapsedBar: LinearLayout
    private lateinit var remoteCollapsedTitle: TextView
    private lateinit var remoteExpandBtn: Button
    private lateinit var remoteConfigCard: LinearLayout
    private lateinit var pcIpInput: EditText
    private lateinit var pcPortInput: EditText
    private lateinit var pcMacInput: EditText
    private lateinit var remoteStatusText: TextView
    private lateinit var webView: WebView

    private lateinit var subUrlInput: EditText
    private lateinit var fetchBtn: Button
    private lateinit var nodeSpinner: Spinner
    private lateinit var proxyBadgeText: TextView
    private lateinit var proxyAddressText: TextView
    private lateinit var proxyDetailText: TextView
    private lateinit var proxyToggleBtn: Button

    private object Palette {
        const val BG = "#F6F7F9"
        const val SURFACE = "#FFFFFF"
        const val SURFACE_2 = "#F1F3F5"
        const val INPUT_BG = "#F9FAFB"
        const val BORDER = "#E5E7EB"
        const val BORDER_ACTIVE = "#E60012"
        const val TEXT = "#111827"
        const val TEXT_SEC = "#4B5563"
        const val MUTED = "#9CA3AF"
        const val ACCENT = "#E60012"
        const val PRIMARY = "#E60012"
        const val GREEN = "#16A34A"
        const val CORAL = "#E60012"
    }

    @SuppressLint("SetJavaScriptEnabled")
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        rootLayout = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setBackgroundColor(Color.parseColor(Palette.BG))
            setPadding(dp(14), dp(12), dp(14), dp(10))
        }

        // Brand Header
        val header = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(dp(2), 0, dp(2), dp(10))
        }
        val brandTitle = TextView(this).apply {
            text = "WinkVPN"
            textSize = 18f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(Palette.TEXT))
        }
        val brandSub = TextView(this).apply {
            text = "Switch 随身控制台"
            textSize = 11f
            setTextColor(Color.parseColor(Palette.ACCENT))
            background = roundedSurface("#102235", "#1E4B6E", 999f, 1)
            setPadding(dp(9), dp(3), dp(9), dp(3))
        }
        header.addView(brandTitle, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        header.addView(brandSub)
        rootLayout.addView(header)

        // Top 2-tab pill bar
        val tabBar = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            setPadding(dp(4), dp(4), dp(4), dp(4))
            background = roundedSurface(Palette.SURFACE, Palette.BORDER, 13f, 1)
        }
        tabRemoteBtn = makeTabButton("遥控电脑 (全协议)") { switchTab(true) }
        tabProxyBtn = makeTabButton("免电脑 · eShop 代理") { switchTab(false) }
        tabBar.addView(tabRemoteBtn, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f).apply { rightMargin = dp(4) })
        tabBar.addView(tabProxyBtn, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        rootLayout.addView(tabBar, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(10)
        })

        // Tab 1: Remote Control + WOL + WebView
        remoteContainer = buildRemoteView()
        rootLayout.addView(remoteContainer, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f))

        // Tab 2: Standalone Phone HTTP Proxy
        proxyContainer = buildProxyView()
        rootLayout.addView(proxyContainer, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f))

        setContentView(rootLayout)
        switchTab(true)
        loadSavedFields()
    }

    @SuppressLint("SetJavaScriptEnabled")
    private fun buildRemoteView(): LinearLayout {
        val box = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
        }

        // Compact collapsed summary bar (shown when config card is collapsed)
        remoteCollapsedBar = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            background = roundedSurface(Palette.SURFACE, Palette.BORDER, 12f, 1)
            setPadding(dp(12), dp(8), dp(8), dp(8))
            visibility = View.GONE
        }
        remoteCollapsedTitle = TextView(this).apply {
            textSize = 12.5f
            typeface = Typeface.MONOSPACE
            setTextColor(Color.parseColor(Palette.TEXT))
            text = "未连接台式机"
        }
        val quickWolChip = makePillAction("WOL", Palette.SURFACE_2, Palette.BORDER) { triggerWol() }
        remoteExpandBtn = makePillAction("配置 ▾", Palette.SURFACE_2, Palette.BORDER) {
            setRemoteExpanded(true)
        }
        remoteCollapsedBar.addView(remoteCollapsedTitle, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        remoteCollapsedBar.addView(quickWolChip, LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply { rightMargin = dp(6) })
        remoteCollapsedBar.addView(remoteExpandBtn)
        box.addView(remoteCollapsedBar, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(8)
        })

        // Expandable connection card
        remoteConfigCard = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            background = roundedSurface(Palette.SURFACE, Palette.BORDER, 16f, 1)
            setPadding(dp(12), dp(12), dp(12), dp(10))
        }

        val cardTop = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(0, 0, 0, dp(8))
        }
        val cardTitle = TextView(this).apply {
            text = "台式机连接与唤醒"
            textSize = 13.5f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(Palette.TEXT))
        }
        val collapseBtn = makePillAction("收起 ▴", Palette.SURFACE_2, Palette.BORDER) {
            setRemoteExpanded(false)
        }
        cardTop.addView(cardTitle, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        cardTop.addView(collapseBtn)
        remoteConfigCard.addView(cardTop)

        val row1 = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL }
        pcIpInput = makeEditText("台式机 IP (例 192.168.1.50)")
        pcPortInput = makeEditText("17890")
        row1.addView(pcIpInput, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 2.3f).apply { rightMargin = dp(8) })
        row1.addView(pcPortInput, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        remoteConfigCard.addView(row1, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(8)
        })

        pcMacInput = makeEditText("台式机 MAC (WOL唤醒用, 例 AA:BB:CC:DD:EE:FF)")
        remoteConfigCard.addView(pcMacInput, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(10)
        })

        val btnRow = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
        }
        val wolBtn = makeActionButton("唤醒台式机 (WOL)", Palette.SURFACE_2, Palette.BORDER) { triggerWol() }
        val connBtn = makeActionButton("连接遥控面板", Palette.PRIMARY, null) { connectRemote() }
        btnRow.addView(wolBtn, LinearLayout.LayoutParams(0, dp(42), 1f).apply { rightMargin = dp(8) })
        btnRow.addView(connBtn, LinearLayout.LayoutParams(0, dp(42), 1f))
        remoteConfigCard.addView(btnRow)

        remoteStatusText = TextView(this).apply {
            textSize = 11.5f
            setTextColor(Color.parseColor(Palette.TEXT_SEC))
            setPadding(dp(2), dp(8), dp(2), 0)
            text = "提示：台式机运行 WinkVPN 后，填好 IP 即可免切屏遥控"
        }
        remoteConfigCard.addView(remoteStatusText)

        box.addView(remoteConfigCard, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(10)
        })

        // Embedded WebView container
        val webWrap = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            background = roundedSurface(Palette.SURFACE, Palette.BORDER, 16f, 1)
            setPadding(dp(2), dp(2), dp(2), dp(2))
            clipToOutline = true
        }
        webView = WebView(this).apply {
            setBackgroundColor(Color.parseColor(Palette.BG))
            settings.javaScriptEnabled = true
            settings.domStorageEnabled = true
            settings.cacheMode = WebSettings.LOAD_NO_CACHE
            webViewClient = object : WebViewClient() {
                override fun shouldOverrideUrlLoading(view: WebView?, request: WebResourceRequest?): Boolean = false
            }
        }
        webWrap.addView(webView, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT))
        box.addView(webWrap, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f))
        return box
    }

    private fun buildProxyView(): ScrollView {
        val scroll = ScrollView(this)
        val box = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(0, dp(2), 0, dp(24))
        }

        // Card 1: Hero Proxy Status & Switch Server Display
        val heroCard = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            background = roundedSurface(Palette.SURFACE, Palette.BORDER, 16f, 1)
            setPadding(dp(14), dp(14), dp(14), dp(14))
        }
        val heroTop = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(0, 0, 0, dp(10))
        }
        val heroTitle = TextView(this).apply {
            text = "手机端代理服务器"
            textSize = 14.5f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(Palette.TEXT))
        }
        proxyBadgeText = TextView(this).apply {
            text = "未启动"
            textSize = 11f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(Palette.TEXT_SEC))
            background = roundedSurface(Palette.SURFACE_2, Palette.BORDER, 999f, 1)
            setPadding(dp(10), dp(3), dp(10), dp(3))
        }
        heroTop.addView(heroTitle, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        heroTop.addView(proxyBadgeText)
        heroCard.addView(heroTop)

        val addrRow = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            background = roundedSurface(Palette.INPUT_BG, Palette.BORDER, 12f, 1)
            setPadding(dp(12), dp(10), dp(10), dp(10))
        }
        proxyAddressText = TextView(this).apply {
            textSize = 14f
            typeface = Typeface.MONOSPACE
            setTextColor(Color.parseColor(Palette.ACCENT))
        }
        val copyAddrBtn = makePillAction("复制 IP", Palette.SURFACE_2, Palette.BORDER) {
            val ip = getLocalWifiIPv4()
            if (ip.isNullOrBlank()) {
                toast("当前未连接 Wi-Fi")
            } else {
                copyToClipboard(ip)
                toast("已复制代理 IP：$ip")
            }
        }
        addrRow.addView(proxyAddressText, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        addrRow.addView(copyAddrBtn)
        heroCard.addView(addrRow, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(10)
        })

        proxyToggleBtn = makeActionButton("开启手机端下载代理", Palette.PRIMARY, null) { togglePhoneProxy() }
        heroCard.addView(proxyToggleBtn, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(46)))

        proxyDetailText = TextView(this).apply {
            textSize = 11.5f
            setTextColor(Color.parseColor(Palette.TEXT_SEC))
            setPadding(dp(2), dp(8), dp(2), 0)
        }
        heroCard.addView(proxyDetailText)

        box.addView(heroCard, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(12)
        })

        // Card 2: Subscription & Node Selector
        val subCard = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            background = roundedSurface(Palette.SURFACE, Palette.BORDER, 16f, 1)
            setPadding(dp(14), dp(14), dp(14), dp(14))
        }
        val subTitle = TextView(this).apply {
            text = "订阅与节点选择"
            textSize = 14f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(Palette.TEXT))
            setPadding(0, 0, 0, dp(10))
        }
        subCard.addView(subTitle)

        subUrlInput = makeEditText("订阅链接 (https://...)")
        subCard.addView(subUrlInput, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(8)
        })

        fetchBtn = makeActionButton("拉取订阅节点", Palette.SURFACE_2, Palette.BORDER) { fetchSubNodes() }
        subCard.addView(fetchBtn, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(42)).apply {
            bottomMargin = dp(10)
        })

        val spinnerWrap = LinearLayout(this).apply {
            background = roundedSurface(Palette.INPUT_BG, Palette.BORDER, 11f, 1)
            setPadding(dp(6), dp(2), dp(6), dp(2))
        }
        nodeSpinner = Spinner(this)
        spinnerWrap.addView(nodeSpinner, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT))
        subCard.addView(spinnerWrap)

        box.addView(subCard, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(12)
        })

        // Card 3: Guide
        val guideCard = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            background = roundedSurface(Palette.SURFACE, Palette.BORDER, 16f, 1)
            setPadding(dp(14), dp(14), dp(14), dp(14))
        }
        val guideTitle = TextView(this).apply {
            text = "Switch 手机端使用说明"
            textSize = 13.5f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(Palette.TEXT))
            setPadding(0, 0, 0, dp(6))
        }
        val guideBody = TextView(this).apply {
            textSize = 12.5f
            setLineSpacing(0f, 1.35f)
            setTextColor(Color.parseColor(Palette.TEXT_SEC))
            text = "1. 无需 Root、无需开电脑，适合 Switch 逛 eShop、下载游戏更新与《舞力全开》。\n2. 打开 Switch「互联网设置 → 更改设置 → 代理服务器 → 开启」，填入上方手机 IP 与端口 17891。\n3. 注意：联机对战（马车/怪猎 UDP + NAT A/B）仍需在电脑端开启透明网关。"
        }
        guideCard.addView(guideTitle)
        guideCard.addView(guideBody)
        box.addView(guideCard)

        scroll.addView(box)
        refreshProxyInfo()
        return scroll
    }

    private fun switchTab(isRemote: Boolean) {
        TransitionManager.beginDelayedTransition(rootLayout, AutoTransition().setDuration(200))
        remoteContainer.visibility = if (isRemote) View.VISIBLE else View.GONE
        proxyContainer.visibility = if (isRemote) View.GONE else View.VISIBLE

        tabRemoteBtn.background = rippleSurface(
            if (isRemote) Palette.PRIMARY else "#00000000",
            null,
            "#33FFFFFF",
            10f
        )
        tabRemoteBtn.setTextColor(Color.parseColor(if (isRemote) "#FFFFFF" else Palette.TEXT_SEC))

        tabProxyBtn.background = rippleSurface(
            if (!isRemote) Palette.PRIMARY else "#00000000",
            null,
            "#33FFFFFF",
            10f
        )
        tabProxyBtn.setTextColor(Color.parseColor(if (!isRemote) "#FFFFFF" else Palette.TEXT_SEC))
    }

    private fun setRemoteExpanded(expanded: Boolean) {
        remotePanelExpanded = expanded
        TransitionManager.beginDelayedTransition(remoteContainer, AutoTransition().setDuration(220))
        remoteConfigCard.visibility = if (expanded) View.VISIBLE else View.GONE
        remoteCollapsedBar.visibility = if (expanded) View.GONE else View.VISIBLE
        val ip = pcIpInput.text.toString().trim()
        val port = pcPortInput.text.toString().trim().ifBlank { "17890" }
        remoteCollapsedTitle.text = if (ip.isNotBlank()) "已连接 $ip:$port" else "未配置台式机 IP"
    }

    private fun loadSavedFields() {
        pcIpInput.setText(prefs.getString("pc_ip", ""))
        pcPortInput.setText(prefs.getString("pc_port", "17890"))
        pcMacInput.setText(prefs.getString("pc_mac", ""))
        subUrlInput.setText(prefs.getString("sub_url", ""))

        val ip = pcIpInput.text.toString().trim()
        val port = pcPortInput.text.toString().trim().ifBlank { "17890" }
        if (ip.isNotBlank()) {
            webView.loadUrl("http://$ip:$port")
            setRemoteExpanded(false)
        }
    }

    private fun saveRemotePrefs() {
        prefs.edit()
            .putString("pc_ip", pcIpInput.text.toString().trim())
            .putString("pc_port", pcPortInput.text.toString().trim().ifBlank { "17890" })
            .putString("pc_mac", pcMacInput.text.toString().trim())
            .apply()
    }

    private fun connectRemote() {
        saveRemotePrefs()
        val ip = pcIpInput.text.toString().trim()
        val port = pcPortInput.text.toString().trim().ifBlank { "17890" }
        if (ip.isBlank()) {
            toast("请先填写台式机局域网 IP")
            return
        }
        remoteStatusText.text = "正在连接 http://$ip:$port ..."
        webView.loadUrl("http://$ip:$port")
        setRemoteExpanded(false)
    }

    private fun triggerWol() {
        saveRemotePrefs()
        val mac = pcMacInput.text.toString().trim()
        val ip = pcIpInput.text.toString().trim()
        val port = pcPortInput.text.toString().trim().ifBlank { "17890" }
        if (mac.isBlank()) {
            setRemoteExpanded(true)
            toast("请先填写台式机网卡 MAC 地址")
            return
        }
        lifecycleScope.launch {
            remoteStatusText.text = "正在发送 WOL 唤醒包..."
            val sendRes = withContext(Dispatchers.IO) {
                runCatching { WolSender.sendMagicPacket(mac, ip) }
            }
            if (sendRes.isFailure) {
                remoteStatusText.text = "唤醒发送失败: ${sendRes.exceptionOrNull()?.message}"
                toast("唤醒发送失败")
                return@launch
            }
            if (ip.isBlank()) {
                remoteStatusText.text = "已发送 WOL 唤醒包"
                toast("已发送 WOL 唤醒包")
                return@launch
            }
            remoteStatusText.text = "已发送 WOL，等待台式机上线..."
            toast("已发送 WOL 唤醒包，等待上线")
            for (i in 1..20) {
                val up = withContext(Dispatchers.IO) { checkPcAlive(ip, port) }
                if (up) {
                    remoteStatusText.text = "台式机已上线，已连接面板"
                    webView.loadUrl("http://$ip:$port")
                    setRemoteExpanded(false)
                    return@launch
                }
                delay(1500)
            }
            remoteStatusText.text = "等待超时：请确认主板 BIOS 已开启 Wake on PCIe/LAN"
        }
    }

    private fun checkPcAlive(ip: String, port: String): Boolean {
        return runCatching {
            val conn = (URL("http://$ip:$port/api/status").openConnection() as HttpURLConnection).apply {
                connectTimeout = 1200
                readTimeout = 1200
            }
            conn.responseCode in 200..299
        }.getOrDefault(false)
    }

    private fun fetchSubNodes() {
        val url = subUrlInput.text.toString().trim()
        if (url.isBlank()) {
            toast("请先输入订阅链接")
            return
        }
        prefs.edit().putString("sub_url", url).apply()
        lifecycleScope.launch {
            fetchBtn.isEnabled = false
            fetchBtn.text = "正在拉取订阅..."
            val res = withContext(Dispatchers.IO) {
                runCatching { SubClient.fetchNodes(url) }
            }
            fetchBtn.isEnabled = true
            fetchBtn.text = "拉取订阅节点"

            res.onSuccess { list ->
                parsedNodes = list
                val adapter = object : ArrayAdapter<SubNode>(
                    this@MainActivity,
                    android.R.layout.simple_spinner_dropdown_item,
                    list
                ) {
                    override fun getView(position: Int, convertView: View?, parent: ViewGroup): View {
                        return (super.getView(position, convertView, parent) as TextView).apply {
                            setTextColor(Color.parseColor(Palette.TEXT))
                            textSize = 13f
                            setPadding(dp(10), dp(10), dp(10), dp(10))
                        }
                    }

                    override fun getDropDownView(position: Int, convertView: View?, parent: ViewGroup): View {
                        return (super.getDropDownView(position, convertView, parent) as TextView).apply {
                            setBackgroundColor(Color.parseColor(Palette.SURFACE_2))
                            setTextColor(Color.parseColor(Palette.TEXT))
                            textSize = 13f
                            setPadding(dp(14), dp(12), dp(14), dp(12))
                        }
                    }
                }
                nodeSpinner.adapter = adapter
                val prefIdx = list.indexOfFirst { it.tag.contains("日本") || it.tag.contains("香港") }
                if (prefIdx >= 0) nodeSpinner.setSelection(prefIdx)
                toast("已加载 ${list.size} 个节点")
            }.onFailure {
                toast(it.message ?: "拉取失败")
            }
        }
    }

    private fun togglePhoneProxy() {
        if (ProxyService.isRunning) {
            startService(Intent(this, ProxyService::class.java).apply { action = ProxyService.ACTION_STOP })
            refreshProxyInfo()
            return
        }
        if (parsedNodes.isEmpty()) {
            toast("请先点击「拉取订阅节点」")
            return
        }
        val selected = (nodeSpinner.selectedItem as? SubNode) ?: parsedNodes.first()
        val cfgText = SubClient.buildMixedProxyConfig(parsedNodes, selected.tag, 17891)
        val cfgFile = File(filesDir, "proxy-config.json")
        cfgFile.writeText(cfgText, Charsets.UTF_8)

        val intent = Intent(this, ProxyService::class.java).apply {
            action = ProxyService.ACTION_START
            putExtra(ProxyService.EXTRA_CONFIG_PATH, cfgFile.absolutePath)
            putExtra(ProxyService.EXTRA_NODE_TAG, selected.tag)
        }
        ContextCompat.startForegroundService(this, intent)

        lifecycleScope.launch {
            delay(500)
            refreshProxyInfo()
        }
    }

    private fun refreshProxyInfo() {
        val phoneIp = getLocalWifiIPv4() ?: "未连接 Wi-Fi"
        val running = ProxyService.isRunning
        proxyBadgeText.text = if (running) "运行中" else "未启动"
        proxyBadgeText.setTextColor(Color.parseColor(if (running) "#059669" else Palette.TEXT_SEC))
        proxyBadgeText.background = roundedSurface(
            if (running) "#102C24" else Palette.SURFACE_2,
            if (running) Palette.GREEN else Palette.BORDER,
            999f,
            1
        )
        proxyAddressText.text = "$phoneIp : 17891"
        proxyToggleBtn.text = if (running) "停止手机端代理" else "开启手机端下载代理"
        proxyToggleBtn.background = rippleSurface(
            if (running) Palette.CORAL else Palette.PRIMARY,
            null,
            "#33FFFFFF",
            12f
        )
        val err = ProxyService.lastError?.let { "最近错误: $it" }
            ?: if (running) "正在后台运行，Switch 填写上方 IP 与端口 17891 即可使用。" else "点击上方按钮启动本地 HTTP/SOCKS5 混合代理。"
        proxyDetailText.text = err
    }

    private fun getLocalWifiIPv4(): String? {
        val cm = getSystemService(Context.CONNECTIVITY_SERVICE) as ConnectivityManager
        val active = cm.activeNetwork ?: return null
        val lp: LinkProperties = cm.getLinkProperties(active) ?: return null
        for (la in lp.linkAddresses) {
            val addr = la.address
            if (addr is Inet4Address && !addr.isLoopbackAddress) {
                return addr.hostAddress
            }
        }
        return null
    }

    private fun copyToClipboard(text: String) {
        val cm = getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
        cm.setPrimaryClip(ClipData.newPlainText("WinkVPN", text))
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
        val mask = roundedSurface("#FFFFFFFF", null, radiusDp, 0)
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

    private fun makeActionButton(label: String, fillHex: String, strokeHex: String?, onClick: () -> Unit): Button = Button(this).apply {
        text = label
        textSize = 13f
        typeface = Typeface.DEFAULT_BOLD
        isAllCaps = false
        minHeight = 0
        minimumHeight = 0
        setTextColor(Color.WHITE)
        background = rippleSurface(fillHex, strokeHex, "#33FFFFFF", 11f)
        stateListAnimator = null
        setOnClickListener { onClick() }
    }

    private fun makePillAction(label: String, fillHex: String, strokeHex: String, onClick: () -> Unit): Button = Button(this).apply {
        text = label
        textSize = 11.5f
        isAllCaps = false
        minHeight = 0
        minimumHeight = 0
        minWidth = 0
        minimumWidth = 0
        setPadding(dp(10), dp(5), dp(10), dp(5))
        setTextColor(Color.parseColor(Palette.TEXT))
        background = rippleSurface(fillHex, strokeHex, "#33FFFFFF", 8f)
        stateListAnimator = null
        setOnClickListener { onClick() }
    }

    private fun makeEditText(hintStr: String): EditText = EditText(this).apply {
        hint = hintStr
        textSize = 13f
        setTextColor(Color.parseColor(Palette.TEXT))
        setHintTextColor(Color.parseColor(Palette.MUTED))
        background = roundedSurface(Palette.INPUT_BG, Palette.BORDER, 11f, 1)
        setPadding(dp(12), dp(11), dp(12), dp(11))
    }

    private fun toast(msg: String) {
        Toast.makeText(this, msg, Toast.LENGTH_SHORT).show()
    }

    private fun dp(v: Int): Int = (v * resources.displayMetrics.density).toInt()
}
