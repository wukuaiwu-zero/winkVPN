package com.winkvpn.android

import android.content.Intent
import android.content.SharedPreferences
import android.graphics.Color
import android.graphics.Typeface
import android.text.TextUtils
import android.transition.AutoTransition
import android.transition.TransitionManager
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import androidx.appcompat.app.AlertDialog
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
    private val prefs: SharedPreferences,
    private val rootLayout: ViewGroup
) {
    companion object {
        const val PROXY_PORT = 17891
    }

    private var parsedNodes: List<SubNode> = emptyList()
    private var selectedProxyTag: String = ""
    private var subExpanded = true

    private lateinit var proxyOrbital: QuantumOrbitalView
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
            setPadding(0, 0, 0, ctx.dp(14))
        }
        val deckTitle = TextView(ctx).apply {
            text = "免电脑 · 手机本地代理"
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
            LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ctx.dp(146)).apply {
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

        // Deck Footer
        val deckFoot = LinearLayout(ctx).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(0, ctx.dp(12), 0, 0)
        }
        val divider = View(ctx).apply { setBackgroundColor(Color.parseColor(P.DIVIDER)) }
        deck.addView(divider, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ctx.dp(1)))
        val hintText = TextView(ctx).apply {
            text = "适合 eShop、更新下载与《舞力全开》"
            textSize = 11.5f
            setTextColor(Color.parseColor(P.CABIN_MUTED))
        }
        val guideLink = TextView(ctx).apply {
            text = "填写方法 →"
            textSize = 12f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(if (P.IS_CABIN_DARK) P.CYAN_BRIGHT else P.CYAN))
            setPadding(ctx.dp(8), ctx.dp(2), 0, ctx.dp(2))
            setOnClickListener { showProxyGuideDialog() }
        }
        deckFoot.addView(hintText, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        deckFoot.addView(guideLink)
        deck.addView(deckFoot)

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

        proxySubToggleBtn = TextView(ctx).apply {
            text = "更新订阅 ▾"
            textSize = 12f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.CYAN_INK))
            setPadding(ctx.dp(8), ctx.dp(4), ctx.dp(4), ctx.dp(4))
            setOnClickListener {
                subExpanded = !subExpanded
                applySubVisibility(true)
            }
        }
        nodeHeader.addView(proxySubToggleBtn)
        nodeCard.addView(nodeHeader)

        // Tap row to pick node via AlertDialog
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
            text = "在下方填入订阅链接并拉取"
            textSize = 11.5f
            setTextColor(Color.parseColor(P.MUTED))
            setPadding(0, ctx.dp(2), 0, 0)
        }
        pickerTextCol.addView(proxyNodeNameText)
        pickerTextCol.addView(proxyNodeMetaText)
        val chevron = TextView(ctx).apply {
            text = "切换 ›"
            textSize = 12f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.TEXT_SEC))
        }
        pickerRow.addView(pickerTextCol, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f).apply { rightMargin = ctx.dp(8) })
        pickerRow.addView(chevron)
        nodeCard.addView(pickerRow)

        // Collapsible subscription input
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
        nodeCard.addView(proxySubBody)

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
        if (cur != null) {
            selectedProxyTag = cur.tag
            proxyNodeNameText.text = cur.tag
            proxyNodeMetaText.text = "${cur.type.uppercase()} · 共 ${parsedNodes.size} 个可用节点"
        } else {
            proxyNodeNameText.text = "尚未拉取节点"
            proxyNodeMetaText.text = "在下方填入订阅链接并拉取"
        }
        proxyOrbital.setState(
            isActive = running,
            title = if (running) "代理运行中" else "代理待机",
            metric = if (running) ":$PROXY_PORT" else "READY",
            subtitle = if (cur != null) cur.type.uppercase() else "未选节点"
        )
        applySubVisibility(false)
    }

    private fun applySubVisibility(animate: Boolean) {
        if (animate) TransitionManager.beginDelayedTransition(rootLayout, AutoTransition().setDuration(180))
        proxySubBody.visibility = if (subExpanded) View.VISIBLE else View.GONE
        proxySubToggleBtn.text = if (subExpanded) "收起 ▴" else "更新订阅 ▾"
    }

    private fun showProxyGuideDialog() {
        AlertDialog.Builder(activity)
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
            activity.toast("请先拉取订阅节点")
            return
        }
        val labels = parsedNodes.map { "${it.tag}  (${it.type.uppercase()})" }.toTypedArray()
        val checked = parsedNodes.indexOfFirst { it.tag == selectedProxyTag }.coerceAtLeast(0)
        AlertDialog.Builder(activity)
            .setTitle("选择代理节点")
            .setSingleChoiceItems(labels, checked) { dialog, which ->
                selectedProxyTag = parsedNodes[which].tag
                prefs.edit().putString("proxy_node_tag", selectedProxyTag).apply()
                refreshUI()
                dialog.dismiss()
            }
            .setNegativeButton("取消", null)
            .show()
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
                subExpanded = false
                refreshUI()
                activity.toast("已拉取 ${nodes.size} 个节点")
            }.onFailure {
                activity.toast(it.message ?: "拉取订阅失败")
            }
        }
    }

    private fun toggleLocalProxy() {
        if (ProxyService.isRunning) {
            proxyOrbital.triggerSurge()
            activity.startService(Intent(activity, ProxyService::class.java).apply { action = ProxyService.ACTION_STOP })
            activity.lifecycleScope.launch {
                delay(350)
                refreshUI()
            }
            activity.toast("已停止手机代理")
            return
        }
        if (parsedNodes.isEmpty()) {
            subExpanded = true
            applySubVisibility(true)
            activity.toast("请先拉取订阅节点")
            return
        }
        val tag = selectedProxyTag.ifBlank { parsedNodes.first().tag }
        val cfgJson = SubClient.buildMixedProxyConfig(parsedNodes, tag, PROXY_PORT)
        val cfgFile = File(activity.filesDir, "phone-proxy.json")
        cfgFile.writeText(cfgJson, Charsets.UTF_8)

        val intent = Intent(activity, ProxyService::class.java).apply {
            action = ProxyService.ACTION_START
            putExtra(ProxyService.EXTRA_CONFIG_PATH, cfgFile.absolutePath)
            putExtra(ProxyService.EXTRA_NODE_TAG, tag)
        }
        ContextCompat.startForegroundService(activity, intent)
        proxyOrbital.triggerSurge()
        activity.lifecycleScope.launch {
            delay(500)
            refreshUI()
            ProxyService.lastError?.let { activity.toast(it) }
        }
        activity.toast("手机代理已启动 (:$PROXY_PORT)")
    }
}
