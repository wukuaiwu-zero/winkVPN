package com.winkvpn.android

import android.annotation.SuppressLint
import android.content.Context
import android.content.Intent
import android.graphics.Color
import android.net.ConnectivityManager
import android.net.LinkProperties
import android.os.Build
import android.os.Bundle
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

    private lateinit var remoteContainer: LinearLayout
    private lateinit var proxyContainer: ScrollView
    private lateinit var tabRemoteBtn: Button
    private lateinit var tabProxyBtn: Button

    private lateinit var pcIpInput: EditText
    private lateinit var pcPortInput: EditText
    private lateinit var pcMacInput: EditText
    private lateinit var remoteStatusText: TextView
    private lateinit var webView: WebView

    private lateinit var subUrlInput: EditText
    private lateinit var nodeSpinner: Spinner
    private lateinit var proxyInfoText: TextView
    private lateinit var proxyToggleBtn: Button

    @SuppressLint("SetJavaScriptEnabled")
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        val root = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setBackgroundColor(Color.parseColor("#0F172A"))
            setPadding(dp(12), dp(10), dp(12), dp(10))
        }

        // Top 2-tab bar
        val tabBar = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            setPadding(dp(4), dp(4), dp(4), dp(4))
            setBackgroundColor(Color.parseColor("#1E293B"))
        }
        tabRemoteBtn = makeTabButton("遥控电脑 (全协议)") { switchTab(true) }
        tabProxyBtn = makeTabButton("免电脑 · eShop 代理") { switchTab(false) }
        tabBar.addView(tabRemoteBtn, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        tabBar.addView(tabProxyBtn, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        root.addView(tabBar, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT))

        // Tab 1: Remote Control + WOL + WebView
        remoteContainer = buildRemoteView()
        root.addView(remoteContainer, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f))

        // Tab 2: Standalone Phone HTTP Proxy
        proxyContainer = buildProxyView()
        root.addView(proxyContainer, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f))

        setContentView(root)
        switchTab(true)
        loadSavedFields()
    }

    @SuppressLint("SetJavaScriptEnabled")
    private fun buildRemoteView(): LinearLayout {
        val box = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(0, dp(10), 0, 0)
        }

        val row1 = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL }
        pcIpInput = makeEditText("台式机 IP (例 192.168.1.50)")
        pcPortInput = makeEditText("17890")
        row1.addView(pcIpInput, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 2.3f))
        row1.addView(pcPortInput, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        box.addView(row1)

        pcMacInput = makeEditText("台式机 MAC (WOL唤醒用, 例 AA:BB:CC:DD:EE:FF)")
        box.addView(pcMacInput)

        val btnRow = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            setPadding(0, dp(6), 0, dp(6))
        }
        val wolBtn = makeActionButton("唤醒台式机 (WOL)", "#334155") { triggerWol() }
        val connBtn = makeActionButton("连接遥控面板", "#2563EB") { connectRemote() }
        btnRow.addView(wolBtn, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f).apply { rightMargin = dp(6) })
        btnRow.addView(connBtn, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        box.addView(btnRow)

        remoteStatusText = TextView(this).apply {
            textSize = 12f
            setTextColor(Color.parseColor("#94A3B8"))
            setPadding(0, 0, 0, dp(6))
            text = "提示：台式机端运行 WinkVPN 后，填好 IP 即可免切屏遥控"
        }
        box.addView(remoteStatusText)

        webView = WebView(this).apply {
            setBackgroundColor(Color.parseColor("#0F172A"))
            settings.javaScriptEnabled = true
            settings.domStorageEnabled = true
            settings.cacheMode = WebSettings.LOAD_NO_CACHE
            webViewClient = object : WebViewClient() {
                override fun shouldOverrideUrlLoading(view: WebView?, request: WebResourceRequest?): Boolean = false
            }
        }
        box.addView(webView, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f))
        return box
    }

    private fun buildProxyView(): ScrollView {
        val scroll = ScrollView(this)
        val box = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(0, dp(12), 0, dp(20))
        }

        val info = TextView(this).apply {
            textSize = 13f
            setTextColor(Color.parseColor("#CBD5E1"))
            text = "无需 Root、无需开电脑，用于 Switch 逛 eShop 与满速下载游戏/更新。（注：联机对战 UDP 仍需使用电脑端透明网关）"
            setPadding(0, 0, 0, dp(10))
        }
        box.addView(info)

        subUrlInput = makeEditText("订阅链接 (https://...)")
        box.addView(subUrlInput)

        val fetchBtn = makeActionButton("拉取订阅节点", "#334155") { fetchSubNodes() }
        box.addView(fetchBtn, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            topMargin = dp(8)
            bottomMargin = dp(10)
        })

        nodeSpinner = Spinner(this)
        box.addView(nodeSpinner, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(10)
        })

        proxyToggleBtn = makeActionButton("开启手机端下载代理", "#2563EB") { togglePhoneProxy() }
        box.addView(proxyToggleBtn, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT))

        proxyInfoText = TextView(this).apply {
            textSize = 13f
            setTextColor(Color.parseColor("#93C5FD"))
            setPadding(dp(10), dp(12), dp(10), dp(12))
            setBackgroundColor(Color.parseColor("#1E293B"))
        }
        box.addView(proxyInfoText, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            topMargin = dp(12)
        })

        scroll.addView(box)
        refreshProxyInfo()
        return scroll
    }

    private fun switchTab(isRemote: Boolean) {
        remoteContainer.visibility = if (isRemote) View.VISIBLE else View.GONE
        proxyContainer.visibility = if (isRemote) View.GONE else View.VISIBLE
        tabRemoteBtn.setBackgroundColor(Color.parseColor(if (isRemote) "#2563EB" else "#1E293B"))
        tabProxyBtn.setBackgroundColor(Color.parseColor(if (!isRemote) "#2563EB" else "#1E293B"))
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
    }

    private fun triggerWol() {
        saveRemotePrefs()
        val mac = pcMacInput.text.toString().trim()
        val ip = pcIpInput.text.toString().trim()
        val port = pcPortInput.text.toString().trim().ifBlank { "17890" }
        if (mac.isBlank()) {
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
                return@launch
            }
            if (ip.isBlank()) {
                remoteStatusText.text = "已发送 WOL 唤醒包"
                return@launch
            }
            remoteStatusText.text = "已发送 WOL，等待台式机上线..."
            for (i in 1..20) {
                val up = withContext(Dispatchers.IO) { checkPcAlive(ip, port) }
                if (up) {
                    remoteStatusText.text = "台式机已上线，已连接面板"
                    webView.loadUrl("http://$ip:$port")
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
            toast("正在拉取订阅...")
            val res = withContext(Dispatchers.IO) {
                runCatching { SubClient.fetchNodes(url) }
            }
            res.onSuccess { list ->
                parsedNodes = list
                val adapter = ArrayAdapter(this@MainActivity, android.R.layout.simple_spinner_dropdown_item, list)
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
            proxyToggleBtn.text = "开启手机端下载代理"
            proxyToggleBtn.setBackgroundColor(Color.parseColor("#2563EB"))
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
        val status = if (ProxyService.isRunning) "运行中" else "未启动"
        proxyToggleBtn.text = if (ProxyService.isRunning) "停止手机端代理" else "开启手机端下载代理"
        proxyToggleBtn.setBackgroundColor(Color.parseColor(if (ProxyService.isRunning) "#DC2626" else "#2563EB"))
        val err = ProxyService.lastError?.let { "\n最近错误: $it" } ?: ""
        proxyInfoText.text = "状态：$status\nSwitch 代理服务器：$phoneIp\nSwitch 代理端口：17891\n\nSwitch 填写路径：互联网设置 -> 更改设置 -> 代理服务器开启$err"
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

    private fun makeTabButton(label: String, onClick: () -> Unit): Button = Button(this).apply {
        text = label
        textSize = 13f
        isAllCaps = false
        setTextColor(Color.WHITE)
        setOnClickListener { onClick() }
    }

    private fun makeActionButton(label: String, hex: String, onClick: () -> Unit): Button = Button(this).apply {
        text = label
        textSize = 13f
        isAllCaps = false
        setTextColor(Color.WHITE)
        setBackgroundColor(Color.parseColor(hex))
        setOnClickListener { onClick() }
    }

    private fun makeEditText(hintStr: String): EditText = EditText(this).apply {
        hint = hintStr
        textSize = 13f
        setTextColor(Color.WHITE)
        setHintTextColor(Color.parseColor("#64748B"))
        setBackgroundColor(Color.parseColor("#1E293B"))
        setPadding(dp(10), dp(10), dp(10), dp(10))
    }

    private fun toast(msg: String) {
        Toast.makeText(this, msg, Toast.LENGTH_SHORT).show()
    }

    private fun dp(v: Int): Int = (v * resources.displayMetrics.density).toInt()
}
