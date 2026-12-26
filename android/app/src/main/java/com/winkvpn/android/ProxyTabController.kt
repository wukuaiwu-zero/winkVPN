package com.winkvpn.android

import android.content.Intent
import android.content.SharedPreferences
import android.graphics.Color
import android.graphics.Typeface
import android.text.TextUtils
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import dev.liquidglass.components.GlassDialog
import androidx.appcompat.app.AppCompatActivity
import androidx.core.content.ContextCompat
import androidx.lifecycle.lifecycleScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File

internal class ProxyTabController(
    private val activity: AppCompatActivity,
    private val prefs: SharedPreferences
) {
    companion object {
        const val PROXY_PORT = 17891
    }

    private var parsedNodes: List<SubNode> = emptyList()
    private var selectedProxyTag: String = ""
    private var subscriptionDialog: (() -> Unit)? = null
    private var proxyTransitioning: Boolean = false

    private lateinit var proxyOrbital: QuantumOrbitalView
    private lateinit var proxyBadgePill: TextView
    private lateinit var proxyIpVal: TextView
    private lateinit var proxyPortVal: TextView
    private lateinit var proxyToggleBtn: Button
    private lateinit var proxyNodeNameText: TextView
    private lateinit var proxyNodeMetaText: TextView
    private lateinit var nodeAction: TextView
    private lateinit var proxySubBody: LinearLayout
    private lateinit var subUrlInput: EditText
    private lateinit var fetchBtn: Button

    fun buildView(): ScrollView {
        val ctx = activity
        val scroll = ScrollView(ctx).apply {
            isVerticalScrollBarEnabled = false
        }
        val content = LinearLayout(ctx).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(0, 0, 0, ctx.dp(24))
        }

        // Obsidian Proxy Hero Deck
        val deck = ctx.makeObsidianDeck()
        val deckTop = LinearLayout(ctx).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(0, 0, 0, ctx.dp(2))
        }
        val deckTitle = TextView(ctx).apply {
            text = "手机代理"
            textSize = 15f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.CABIN_TEXT))
        }
        proxyBadgePill = TextView(ctx).apply {
            text = "未启动"
            textSize = 11f
            typeface = Typeface.DEFAULT_BOLD
            setPadding(ctx.dp(10), ctx.dp(4), ctx.dp(10), ctx.dp(4))
        }
        deckTop.addView(deckTitle, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        deckTop.addView(proxyBadgePill)
        deck.addView(deckTop)

        // Quantum Orbital Dial (tappable to toggle proxy)
        proxyOrbital = QuantumOrbitalView(ctx).apply {
            onActionClick = { toggleLocalProxy() }
        }
        deck.addView(
            proxyOrbital,
            LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ctx.dp(216)).apply {
                bottomMargin = ctx.dp(10)
            }
        )

        // Big legible 2-col Switch Proxy readout
        val specWell = LinearLayout(ctx).apply {
            orientation = LinearLayout.HORIZONTAL
            isBaselineAligned = false
            background = ctx.roundedSurface(P.CABIN_WELL, P.CABIN_BORDER, 16f, 1)
            setPadding(ctx.dp(16), ctx.dp(14), ctx.dp(16), ctx.dp(14))
        }
        val ipCol = LinearLayout(ctx).apply { orientation = LinearLayout.VERTICAL }
        ipCol.addView(TextView(ctx).apply {
            text = "代理服务器"
            textSize = 11f
            setTextColor(Color.parseColor(P.CABIN_MUTED))
        })
        proxyIpVal = TextView(ctx).apply {
            text = "192.168.1.88"
            textSize = 20f
            typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
            setTextColor(Color.parseColor(P.CABIN_TEXT))
            setPadding(0, ctx.dp(4), 0, 0)
        }
        ipCol.addView(proxyIpVal)

        val portCol = LinearLayout(ctx).apply {
            orientation = LinearLayout.VERTICAL
            gravity = Gravity.END
        }
        portCol.addView(TextView(ctx).apply {
            text = "端口"
            textSize = 11f
            setTextColor(Color.parseColor(P.CABIN_MUTED))
        })
        proxyPortVal = TextView(ctx).apply {
            text = PROXY_PORT.toString()
            textSize = 20f
            typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
            setTextColor(Color.parseColor(if (P.IS_CABIN_DARK) P.CYAN_BRIGHT else P.CYAN))
            setPadding(0, ctx.dp(4), 0, 0)
        }
        portCol.addView(proxyPortVal)

        specWell.addView(ipCol, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1.8f))
        specWell.addView(portCol, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        deck.addView(specWell, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = ctx.dp(14)
        })

        // Primary Action Pill Button
        proxyToggleBtn = ctx.makeSolidButton("开启手机代理", P.CYAN, P.ON_CYAN, 48) {
            toggleLocalProxy()
        }
        deck.addView(proxyToggleBtn, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ctx.dp(48)).apply {
            bottomMargin = ctx.dp(12)
        })

        content.addView(deck, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = ctx.dp(14)
        })

        // White Node & Subscription Card
        val nodeCard = ctx.makeWhiteCard()
        val nodeHeader = LinearLayout(ctx).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(0, 0, 0, ctx.dp(10))
        }
        nodeHeader.addView(TextView(ctx).apply {
            text = "当前出口节点"
            textSize = 14f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.TEXT))
        }, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))

        nodeCard.addView(nodeHeader)

        // Tap row to pick node via the glass picker
        val pickerRow = LinearLayout(ctx).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            background = ctx.rippleSurface(P.WELL, if (P.IS_DARK) P.BORDER else null, P.RIPPLE, 14f)
            setPadding(ctx.dp(14), ctx.dp(12), ctx.dp(14), ctx.dp(12))
            setOnClickListener {
                it.hapticTap()
                showProxyNodePicker()
            }
        }
        val pickerTextCol = LinearLayout(ctx).apply { orientation = LinearLayout.VERTICAL }
        proxyNodeNameText = TextView(ctx).apply {
            text = "尚未拉取节点"
            textSize = 14f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.TEXT))
            maxLines = 1
            ellipsize = TextUtils.TruncateAt.END
        }
        proxyNodeMetaText = TextView(ctx).apply {
            text = "点击添加订阅链接"
            textSize = 11.5f
            setTextColor(Color.parseColor(P.MUTED))
            setPadding(0, ctx.dp(2), 0, 0)
        }
        pickerTextCol.addView(proxyNodeNameText)
        pickerTextCol.addView(proxyNodeMetaText)
        nodeAction = TextView(ctx).apply {
            text = "切换 ›"
            textSize = 12f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.TEXT_SEC))
        }
        pickerRow.addView(pickerTextCol, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f).apply { rightMargin = ctx.dp(8) })
        pickerRow.addView(nodeAction)
        nodeCard.addView(pickerRow)

        // Reuse the editor so dismissed drafts survive reopening.
        proxySubBody = LinearLayout(ctx).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(0, ctx.dp(12), 0, 0)
        }
        subUrlInput = ctx.makeEditText("订阅链接（https://...）")
        fetchBtn = ctx.makeSolidButton("拉取订阅节点", P.SOLID_BTN_BG, P.SOLID_BTN_TEXT, 44) { fetchSubscription() }
        proxySubBody.addView(subUrlInput, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = ctx.dp(10)
        })
        proxySubBody.addView(fetchBtn, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ctx.dp(44)))

        content.addView(nodeCard)
        scroll.addView(content)
        return scroll
    }

    fun loadSavedPrefs() {
        subUrlInput.setText(prefs.getString("sub_url", ""))
        selectedProxyTag = prefs.getString("proxy_node_tag", "").orEmpty()
    }

    fun refreshUI() {
        val ip = activity.detectWifiIpv4() ?: "未连接 Wi-Fi"
        proxyIpVal.text = ip
        proxyPortVal.text = PROXY_PORT.toString()

        val running = ProxyService.isRunning
        if (running) {
            proxyBadgePill.text = "● 运行中"
            proxyBadgePill.setTextColor(Color.parseColor(P.NAT_GOOD))
            proxyBadgePill.background = activity.roundedSurface(P.NAT_GOOD_BG, null, 999f, 0)
            proxyToggleBtn.text = "停止手机代理"
            proxyToggleBtn.setTextColor(Color.WHITE)
            proxyToggleBtn.background = activity.rippleSurface(P.CORAL, null, "#33FFFFFF", 16f)
        } else {
            proxyBadgePill.text = "未启动"
            proxyBadgePill.setTextColor(Color.parseColor(P.CABIN_MUTED))
            proxyBadgePill.background = activity.roundedSurface(P.CABIN_CHIP_BG, null, 999f, 0)
            proxyToggleBtn.text = "开启手机代理"
            proxyToggleBtn.setTextColor(Color.parseColor(P.ON_CYAN))
            proxyToggleBtn.background = activity.rippleSurface(P.CYAN, null, "#33FFFFFF", 16f)
        }

        val cur = parsedNodes.firstOrNull { it.tag == selectedProxyTag } ?: parsedNodes.firstOrNull()
        nodeAction.text = if (cur == null) "添加 ›" else "切换 ›"
        if (cur != null) {
            selectedProxyTag = cur.tag
            proxyNodeNameText.text = cur.tag
            proxyNodeMetaText.text = "${cur.type.uppercase()} · 共 ${parsedNodes.size} 个可用节点"
        } else {
            proxyNodeNameText.text = "尚未拉取节点"
            proxyNodeMetaText.text = "点击添加订阅链接"
        }
        val hasErr = !running && !ProxyService.lastError.isNullOrBlank()
        val orbMode = when {
            proxyTransitioning -> OrbitalMode.CONNECTING
            running -> OrbitalMode.ACTIVE
            hasErr -> OrbitalMode.DEGRADED
            else -> OrbitalMode.IDLE
        }
        proxyOrbital.setTelemetry(
            throughputNorm = if (running) 0.32f else 0f,
            locked = running
        )
        proxyOrbital.setState(
            isActive = running,
            title = when (orbMode) {
                OrbitalMode.CONNECTING -> if (running) "正在停止…" else "正在启动…"
                OrbitalMode.ACTIVE -> "代理运行中"
                OrbitalMode.DEGRADED -> "代理异常"
                OrbitalMode.IDLE -> "代理待机"
            },
            metric = when (orbMode) {
                OrbitalMode.CONNECTING -> "SYNC"
                OrbitalMode.ACTIVE -> ":$PROXY_PORT"
                OrbitalMode.DEGRADED -> "ERROR"
                OrbitalMode.IDLE -> "READY"
            },
            subtitle = when {
                hasErr -> "轻触重试启动"
                cur != null -> cur.type.uppercase()
                else -> "轻触添加订阅"
            },
            mode = orbMode
        )
    }

    fun showSubscription() {
        if (subscriptionDialog != null) return
        proxySubBody.addOnAttachStateChangeListener(object : View.OnAttachStateChangeListener {
            override fun onViewAttachedToWindow(v: View) = Unit
            override fun onViewDetachedFromWindow(v: View) {
                v.removeOnAttachStateChangeListener(this)
                subscriptionDialog = null
            }
        })
        (proxySubBody.parent as? ViewGroup)?.removeView(proxySubBody)
        subscriptionDialog = GlassDialog.show(activity, "管理订阅", "", "", "关闭", proxySubBody)
    }

    fun showProxyGuideDialog() {
        GlassDialog.show(activity, "Switch 填写代理方法",
                "1. 打开 Switch「系统设置 → 互联网 → 互联网设置」\n" +
                    "2. 选择当前 Wi-Fi →「更改设置」→「代理服务器」改为「开启」\n" +
                    "3. 服务器填入 ${proxyIpVal.text}，端口填入 $PROXY_PORT，保存即可\n\n" +
                    "提示：适合 eShop、游戏更新下载与《舞力全开》；玩《马车》《怪猎》联机请切到「遥控电脑」开启透明网关。",
            "知道了", ""
        )
    }

    private fun showProxyNodePicker() {
        if (parsedNodes.isEmpty()) {
            showSubscription()
            return
        }
        val labels = parsedNodes.map { "${it.tag}  (${it.type.uppercase()})" }.toTypedArray()
        val checked = parsedNodes.indexOfFirst { it.tag == selectedProxyTag }.coerceAtLeast(0)
        activity.showChoices("选择代理节点", labels, checked) { which ->
            selectedProxyTag = parsedNodes[which].tag
            prefs.edit().putString("proxy_node_tag", selectedProxyTag).apply()
            refreshUI()
        }
    }

    private fun fetchSubscription() {
        val url = subUrlInput.text.toString().trim()
        if (url.isBlank()) {
            activity.toast("请先输入订阅链接")
            return
        }
        prefs.edit().putString("sub_url", url).apply()
        fetchBtn.isEnabled = false
        fetchBtn.text = "正在拉取…"
        activity.lifecycleScope.launch {
            val res = withContext(Dispatchers.IO) { runCatching { SubClient.fetchNodes(url) } }
            fetchBtn.isEnabled = true
            fetchBtn.text = "拉取订阅节点"
            res.onSuccess { nodes ->
                parsedNodes = nodes
                if (nodes.none { it.tag == selectedProxyTag }) {
                    selectedProxyTag = nodes.first().tag
                }
                prefs.edit().putString("proxy_node_tag", selectedProxyTag).apply()
                subscriptionDialog?.invoke()
                refreshUI()
                activity.toast("已拉取 ${nodes.size} 个节点")
            }.onFailure {
                activity.toast(it.message ?: "拉取订阅失败")
            }
        }
    }

    private fun toggleLocalProxy() {
        if (proxyTransitioning) return
        if (ProxyService.isRunning) {
            proxyTransitioning = true
            proxyOrbital.triggerSurge()
            refreshUI()
            activity.startService(Intent(activity, ProxyService::class.java).apply { action = ProxyService.ACTION_STOP })
            activity.lifecycleScope.launch {
                delay(350)
                proxyTransitioning = false
                refreshUI()
            }
            activity.toast("已停止手机代理")
            return
        }
        if (parsedNodes.isEmpty()) {
            showSubscription()
            return
        }
        val tag = selectedProxyTag.ifBlank { parsedNodes.first().tag }
        val cfgJson = SubClient.buildMixedProxyConfig(parsedNodes, tag, PROXY_PORT)
        val cfgFile = File(activity.filesDir, "phone-proxy.json")
        cfgFile.writeText(cfgJson, Charsets.UTF_8)

        proxyTransitioning = true
        proxyOrbital.triggerSurge()
        refreshUI()
        val intent = Intent(activity, ProxyService::class.java).apply {
            action = ProxyService.ACTION_START
            putExtra(ProxyService.EXTRA_CONFIG_PATH, cfgFile.absolutePath)
            putExtra(ProxyService.EXTRA_NODE_TAG, tag)
        }
        ContextCompat.startForegroundService(activity, intent)
        activity.lifecycleScope.launch {
            delay(500)
            proxyTransitioning = false
            refreshUI()
            ProxyService.lastError?.let { activity.toast(it) }
        }
        activity.toast("手机代理已启动 (:$PROXY_PORT)")
    }
}
