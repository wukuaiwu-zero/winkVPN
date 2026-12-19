package com.winkvpn.android

import android.content.SharedPreferences
import android.graphics.Color
import android.graphics.drawable.GradientDrawable
import android.transition.AutoTransition
import android.transition.TransitionManager
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import androidx.appcompat.app.AlertDialog
import androidx.appcompat.app.AppCompatActivity
import androidx.lifecycle.lifecycleScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

internal class RemoteTabController(
    private val activity: AppCompatActivity,
    private val prefs: SharedPreferences,
    private val rootLayout: ViewGroup
) {
    private val views = RemoteTabViews()

    private var remoteConfigExpanded = false
    private var remoteFilterGaming = true
    private var remoteStatus: RemoteStatus? = null
    private var remoteDelays = mutableMapOf<String, Int>()
    private var remoteOnline = false
    private var pollingJob: Job? = null
    private var wakePollJob: Job? = null
    private var isBusyAction = false

    fun buildView(): ScrollView {
        return views.build(
            activity,
            RemoteTabViews.Callbacks(
                onToggleConfig = {
                    remoteConfigExpanded = !remoteConfigExpanded
                    applyConfigVisibility(true)
                },
                onSaveConfig = { saveConfigAndConnect() },
                onWake = { triggerWol() },
                onRetry = { pollOnce() },
                onToggleMode = { toggleMode() },
                onToggleBoost = { toggleBoost() },
                onTestNat = { triggerNat() },
                onFilterUdp = {
                    remoteFilterGaming = true
                    renderNodes()
                },
                onFilterAll = {
                    remoteFilterGaming = false
                    renderNodes()
                },
                onTestSpeed = { testAllNodes() },
                onSleep = {
                    confirmPower("立即休眠", "台式机将进入睡眠并断开连接；之后可通过 WOL 一键唤醒。", "sleep")
                },
                onShutdown = {
                    confirmPower("60 秒后关机", "将开始 60 秒倒计时关机；倒计时内可点击「取消关机」撤回。", "shutdown")
                },
                onCancelShutdown = {
                    sendPowerAction("cancel-shutdown", "已取消定时关机")
                }
            )
        )
    }

    fun loadSavedPrefs() {
        views.pcIpInput.setText(prefs.getString("pc_ip", ""))
        views.pcPortInput.setText(prefs.getString("pc_port", "17890"))
        views.pcMacInput.setText(prefs.getString("pc_mac", ""))
    }

    fun updateHeader() {
        val host = currentHost()
        val port = currentPort()
        views.remoteTargetTitle.text = if (host.isNotBlank()) "$host:$port" else "未配置台式机 IP"
        views.remoteTargetDot.background = GradientDrawable().apply {
            shape = GradientDrawable.OVAL
            setColor(Color.parseColor(if (remoteOnline) P.MINT else "#9CA3AF"))
        }
        if (host.isBlank()) {
            remoteConfigExpanded = true
        }
        applyConfigVisibility(false)
    }

    fun startPolling() {
        stopPolling()
        pollingJob = activity.lifecycleScope.launch {
            while (isActive) {
                pollOnce()
                delay(2500)
            }
        }
    }

    fun stopPolling() {
        pollingJob?.cancel()
        pollingJob = null
        wakePollJob?.cancel()
        wakePollJob = null
    }

    private fun currentHost(): String = prefs.getString("pc_ip", "").orEmpty().trim()
    private fun currentPort(): Int = prefs.getString("pc_port", "17890")?.toIntOrNull() ?: 17890
    private fun currentMac(): String = prefs.getString("pc_mac", "").orEmpty().trim()

    private fun applyConfigVisibility(animate: Boolean) {
        if (animate) TransitionManager.beginDelayedTransition(rootLayout, AutoTransition().setDuration(180))
        views.remoteConfigCard.visibility = if (remoteConfigExpanded) View.VISIBLE else View.GONE
        views.remoteConfigToggleBtn.text = if (remoteConfigExpanded) "收起 ▴" else "配置 ▾"
    }

    private fun saveConfigAndConnect() {
        val ip = views.pcIpInput.text.toString().trim()
        val port = views.pcPortInput.text.toString().trim().ifBlank { "17890" }
        val mac = views.pcMacInput.text.toString().trim()
        if (ip.isBlank()) {
            activity.toast("请填写台式机局域网 IP")
            return
        }
        prefs.edit()
            .putString("pc_ip", ip)
            .putString("pc_port", port)
            .putString("pc_mac", mac)
            .apply()
        remoteConfigExpanded = false
        applyConfigVisibility(true)
        updateHeader()
        pollOnce()
    }

    private fun pollOnce() {
        val host = currentHost()
        val port = currentPort()
        if (host.isBlank()) {
            setOnline(false)
            return
        }
        activity.lifecycleScope.launch {
            val res = withContext(Dispatchers.IO) { runCatching { RemoteClient.fetchStatus(host, port) } }
            res.onSuccess { st ->
                remoteStatus = st
                setOnline(true)
                renderState(st)
            }.onFailure {
                setOnline(false)
            }
        }
    }

    private fun setOnline(online: Boolean) {
        if (remoteOnline == online && (views.remoteOfflineDeck.visibility == if (online) View.GONE else View.VISIBLE)) return
        remoteOnline = online
        views.remoteOfflineDeck.visibility = if (online) View.GONE else View.VISIBLE
        views.remoteOnlineWrap.visibility = if (online) View.VISIBLE else View.GONE
        views.remoteTargetDot.background = GradientDrawable().apply {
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
            applyConfigVisibility(true)
            activity.toast("请先填写台式机 MAC 地址")
            return
        }
        activity.lifecycleScope.launch {
            val res = withContext(Dispatchers.IO) { runCatching { WolSender.sendMagicPacket(mac, host) } }
            res.onSuccess {
                views.remoteOfflineHint.text = "已发送 WOL 唤醒包，正在等待台式机上线…"
                activity.toast("已发送 WOL 唤醒指令")
                wakePollJob?.cancel()
                wakePollJob = activity.lifecycleScope.launch {
                    repeat(20) {
                        delay(1500)
                        if (remoteOnline) return@launch
                        pollOnce()
                    }
                }
            }.onFailure {
                activity.toast(it.message ?: "发送 WOL 失败")
            }
        }
    }

    private fun renderState(st: RemoteStatus) {
        val cur = st.nodes.firstOrNull { it.tag == st.selectedTag }
        if (cur != null) {
            views.remoteNodeRegion.text = regionCode(cur.region)
            views.remoteNodeName.text = cur.tag
            val meta = mutableListOf(cur.type.uppercase())
            if (cur.supportsUdp) meta.add("UDP 联机")
            views.remoteNodeProto.text = meta.joinToString(" · ")
        } else {
            views.remoteNodeRegion.text = "--"
            views.remoteNodeName.text = "未选择节点"
            views.remoteNodeProto.text = "请在下方节点列表中选择"
        }

        val isConsoleOnly = st.mode != "global_rule"
        views.remoteModeBtn.text = if (isConsoleOnly) "仅 Switch" else "全局"

        if (st.running) {
            views.remoteBoostBtn.text = "加速运行中 · 点击停止"
            views.remoteBoostBtn.setTextColor(Color.parseColor(P.BOOST_ON_TEXT))
            views.remoteBoostBtn.background = activity.rippleSurface(P.BOOST_ON_BG, null, "#33FFFFFF", 16f)
        } else {
            views.remoteBoostBtn.text = "开启 Switch 加速"
            views.remoteBoostBtn.setTextColor(Color.parseColor(P.ON_CYAN))
            views.remoteBoostBtn.background = activity.rippleSurface(P.CYAN, null, "#33FFFFFF", 16f)
        }

        val nat = st.nat
        if (nat != null) {
            views.remoteNatVal.text = nat.natType
            views.remoteNatDetail.text = nat.detail.ifBlank { nat.label }
            val natColor = when (nat.natType) {
                "NAT A", "NAT B" -> P.NAT_GOOD
                "NAT C", "NAT D" -> P.NAT_WARN
                else -> P.NAT_BAD
            }
            views.remoteNatVal.setTextColor(Color.parseColor(natColor))
        } else {
            views.remoteNatVal.text = "未检测"
            views.remoteNatVal.setTextColor(Color.parseColor(P.CABIN_TEXT))
            views.remoteNatDetail.text = if (st.running) "点击右上「测 NAT」" else "开启加速后可检测"
        }

        val selDelay = cur?.let { remoteDelays[it.tag] }
        val delayStr = when {
            selDelay != null && selDelay >= 0 -> "$selDelay ms"
            selDelay == -1 -> "超时"
            nat != null && nat.rttMs > 0 -> "${nat.rttMs} ms"
            else -> "-- ms"
        }
        views.remoteLatencyVal.text = delayStr
        views.remoteDownVal.text = formatSpeed(st.downBps)

        val orbMetric = if (st.running && st.startedAt > 0L) {
            val totalSec = ((System.currentTimeMillis() - st.startedAt) / 1000L).coerceAtLeast(0L)
            String.format("%02d:%02d:%02d", totalSec / 3600L, (totalSec % 3600L) / 60L, totalSec % 60L)
        } else if (st.running) {
            "ACTIVE"
        } else {
            "READY"
        }
        val natSummary = nat?.natType ?: if (st.running) "待测" else "未测"
        views.remoteOrbital.setState(
            isActive = st.running,
            title = if (st.running) "已开启加速" else "网关待机",
            metric = orbMetric,
            subtitle = "$delayStr · $natSummary"
        )

        val totalKbps = (st.downBps + st.upBps) / 1024.0
        val norm = if (!st.running) {
            0.14f
        } else if (totalKbps <= 0.0) {
            0.24f
        } else {
            (kotlin.math.log10(totalKbps + 1.0) / kotlin.math.log10(4096.0)).toFloat().coerceIn(0.2f, 0.92f)
        }
        views.remoteWaveform.pushSample(norm, st.running)

        renderNodes()
    }

    private fun renderNodes() {
        val st = remoteStatus ?: return
        activity.styleFilterPill(views.remoteFilterUdpBtn, remoteFilterGaming)
        activity.styleFilterPill(views.remoteFilterAllBtn, !remoteFilterGaming)

        val list = if (remoteFilterGaming) {
            st.nodes.filter { it.supportsUdp || it.category == "gaming" }
        } else {
            st.nodes
        }

        views.remoteNodeListWrap.removeAllViews()
        if (list.isEmpty()) {
            views.remoteNodeListWrap.addView(TextView(activity).apply {
                text = if (st.nodes.isEmpty()) "电脑端暂无节点，请先在电脑设置中更新订阅" else "当前筛选下无节点"
                textSize = 12.5f
                setTextColor(Color.parseColor(P.MUTED))
                gravity = Gravity.CENTER
                setPadding(activity.dp(12), activity.dp(20), activity.dp(12), activity.dp(20))
            })
            return
        }

        list.forEachIndexed { idx, node ->
            val row = views.buildNodeRow(
                activity,
                node,
                selected = node.tag == st.selectedTag,
                delayMs = remoteDelays[node.tag],
                onSelect = { tag -> selectNode(tag) }
            )
            views.remoteNodeListWrap.addView(
                row,
                LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
                    if (idx < list.lastIndex) bottomMargin = activity.dp(7)
                }
            )
        }
    }

    private fun toggleBoost() {
        val st = remoteStatus ?: return
        if (isBusyAction) return
        isBusyAction = true
        views.remoteBoostBtn.isEnabled = false
        val host = currentHost()
        val port = currentPort()
        activity.lifecycleScope.launch {
            val res = withContext(Dispatchers.IO) {
                runCatching {
                    if (st.running) RemoteClient.stopBoost(host, port) else RemoteClient.startBoost(host, port)
                }
            }
            isBusyAction = false
            views.remoteBoostBtn.isEnabled = true
            res.onSuccess {
                remoteStatus = it
                renderState(it)
                views.remoteOrbital.triggerSurge()
                activity.toast(if (it.running) "已开启 Switch 加速" else "已停止加速")
            }.onFailure {
                activity.toast(it.message ?: "操作失败")
            }
        }
    }

    private fun toggleMode() {
        val st = remoteStatus ?: return
        val nextMode = if (st.mode == "global_rule") "console_only" else "global_rule"
        val host = currentHost()
        val port = currentPort()
        activity.lifecycleScope.launch {
            val res = withContext(Dispatchers.IO) { runCatching { RemoteClient.setMode(host, port, nextMode) } }
            res.onSuccess {
                remoteStatus = it
                renderState(it)
                activity.toast(if (nextMode == "console_only") "已切为仅 Switch 分流" else "已切为全局规则")
            }.onFailure { activity.toast(it.message ?: "切换失败") }
        }
    }

    private fun selectNode(tag: String) {
        val host = currentHost()
        val port = currentPort()
        activity.lifecycleScope.launch {
            val res = withContext(Dispatchers.IO) { runCatching { RemoteClient.selectNode(host, port, tag) } }
            res.onSuccess {
                remoteStatus = it
                renderState(it)
                activity.toast("已切换：$tag")
            }.onFailure { activity.toast(it.message ?: "切换节点失败") }
        }
    }

    private fun triggerNat() {
        val st = remoteStatus ?: return
        if (!st.running) {
            activity.toast("请先开启加速后再测 NAT")
            return
        }
        views.remoteNatBtn.isEnabled = false
        views.remoteNatBtn.text = "检测中…"
        val host = currentHost()
        val port = currentPort()
        activity.lifecycleScope.launch {
            val res = withContext(Dispatchers.IO) { runCatching { RemoteClient.testNat(host, port) } }
            views.remoteNatBtn.isEnabled = true
            views.remoteNatBtn.text = "测 NAT"
            res.onSuccess {
                remoteStatus = it
                renderState(it)
                activity.toast("NAT 检测完成：${it.nat?.natType ?: "未知"}")
            }.onFailure { activity.toast(it.message ?: "测 NAT 失败") }
        }
    }

    private fun testAllNodes() {
        val st = remoteStatus ?: return
        if (!st.running) {
            activity.toast("请先开启加速后再测速")
            return
        }
        val targets = if (remoteFilterGaming) st.nodes.filter { it.supportsUdp || it.category == "gaming" } else st.nodes
        if (targets.isEmpty()) return
        views.remoteTestSpeedBtn.isEnabled = false
        views.remoteTestSpeedBtn.text = "测速中…"
        val host = currentHost()
        val port = currentPort()
        activity.lifecycleScope.launch {
            targets.forEach { n ->
                val d = withContext(Dispatchers.IO) {
                    runCatching { RemoteClient.testDelay(host, port, n.tag) }.getOrDefault(-1)
                }
                remoteDelays[n.tag] = d
                renderNodes()
            }
            views.remoteTestSpeedBtn.isEnabled = true
            views.remoteTestSpeedBtn.text = "测速"
            activity.toast("已完成 ${targets.size} 个节点测速")
        }
    }

    private fun confirmPower(title: String, msg: String, action: String) {
        AlertDialog.Builder(activity)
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
        activity.lifecycleScope.launch {
            val res = withContext(Dispatchers.IO) { runCatching { RemoteClient.sendPower(host, port, action) } }
            res.onSuccess { activity.toast(okToast) }
                .onFailure { activity.toast(it.message ?: "电源指令发送失败") }
        }
    }
}
