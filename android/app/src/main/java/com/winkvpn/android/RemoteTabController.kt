package com.winkvpn.android

import android.content.SharedPreferences
import android.graphics.Color
import android.graphics.drawable.GradientDrawable
import android.os.SystemClock
import android.transition.AutoTransition
import android.transition.TransitionManager
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import dev.liquidglass.components.GlassDialog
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
    private var statusJob: Job? = null
    private var wakeJob: Job? = null
    private var wakeMessage: OfflineNotice? = null
    private var isBusyAction = false
    private var quickObserver: Job? = null
    private var quickResult: String? = null

    fun buildView(): ScrollView {
        return views.build(
            activity,
            RemoteTabViews.Callbacks(
                onToggleConfig = {
                    remoteConfigExpanded = !remoteConfigExpanded
                    applyConfigVisibility(true)
                },
                onSaveConfig = { saveConfigAndConnect() },
                onQuick = { quickAction() },
                onWatch = { watchDownload() },
                onWake = { triggerWol() },
                onRetry = {
                    if (wakeJob?.isActive != true) wakeMessage = null
                    pollOnce()
                },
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
                onSleep = { confirmSleep() },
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
        renderQuick()
    }

    fun startPolling() {
        stopPolling()
        quickObserver = activity.lifecycleScope.launch { QuickService.state.collect(::displayQuick) }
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
        statusJob?.cancel()
        statusJob = null
        quickObserver?.cancel()
        resetWake()
    }

    private fun resetWake() {
        wakeJob?.cancel()
        wakeJob = null
        wakeMessage = null
        views.remoteWakeBtn.visibility = View.VISIBLE
        views.remoteOfflineTitle.text = "尚未连接台式机"
        views.remoteOfflineHint.text = "请确认电脑版 WinkVPN 已启动。"
    }

    private fun showNotice(notice: OfflineNotice) {
        views.remoteOfflineTitle.text = notice.title
        views.remoteOfflineHint.text = notice.hint
        views.remoteWakeBtn.visibility = if (notice.canWake) View.VISIBLE else View.GONE
        renderQuick()
    }

    private fun renderQuick() {
        if (QuickService.state.value.busy) return
        val st = remoteStatus?.takeIf { remoteOnline }
        views.watchButton.visibility = if (st?.running == true && (st.mode == "download_proxy" || st.idleSeconds > 0)) View.VISIBLE else View.GONE
        views.watchButton.text = when {
            st == null -> ""
            st.idleSeconds > 0 -> "取消倒计时 · ${st.idleSeconds} 秒"
            st.downloadWatch -> "正在守候 · 取消睡眠"
            else -> "下载结束后睡眠"
        }
        val manualWake = wakeMessage?.canWake == false
        views.quickPanel.visibility = if (currentHost().isBlank() || manualWake ||
            (st == null && views.remoteWakeBtn.visibility == View.GONE)) View.GONE else View.VISIBLE
        views.quickButton.isEnabled = true
        views.quickButton.text = when {
            st == null -> "唤醒并加速 Switch"
            st.running -> "停止加速并睡眠"
            else -> "智能选线并加速"
        }
        views.quickHint.text = quickResult ?: when {
            st == null -> "唤醒后按已保存的模式自动选线，可在通知栏查看进度。"
            st.running -> "停止当前线路并恢复电脑网络，完成后再睡眠。"
            st.mode == "download_proxy" -> "轻量下载 · 比较 HTTP 连通性、延迟和历史下载速度。"
            st.mode == "global_rule" -> "全局分流 · 按 UDP 联机质量选线，也会影响电脑流量。"
            else -> "主机网关 · 按 UDP 响应率、延迟和抖动选线。"
        }
    }

    private fun displayQuick(state: QuickState) {
        if (state.busy) {
            views.watchButton.visibility = View.GONE
            statusJob?.cancel()
            resetWake()
            remoteConfigExpanded = false
            applyConfigVisibility(false)
            views.quickPanel.visibility = View.VISIBLE
            views.remoteConfigToggleBtn.isEnabled = false
            views.remoteOnlineWrap.visibility = View.GONE
            views.remoteOfflineDeck.visibility = View.GONE
            views.quickHint.text = state.message
            views.quickButton.isEnabled = state.cancellable
            views.quickButton.text = if (state.cancellable) "取消自动启动" else "正在启动…"
            return
        }
        quickResult = state.message.ifBlank { null }
        views.remoteConfigToggleBtn.isEnabled = true
        views.remoteOnlineWrap.visibility = if (remoteOnline) View.VISIBLE else View.GONE
        views.remoteOfflineDeck.visibility = if (remoteOnline) View.GONE else View.VISIBLE
        renderQuick()
        if (pollingJob != null) pollOnce()
    }

    private fun quickAction() {
        val state = QuickService.state.value
        if (state.busy) {
            if (state.cancellable) QuickService.cancelFrom(activity)
            return
        }
        if (isBusyAction || currentHost().isBlank()) return
        if (remoteOnline && remoteStatus?.running == true) {
            confirmSleep()
            return
        }
        if (android.os.Build.VERSION.SDK_INT >= 33 &&
            activity.checkSelfPermission(android.Manifest.permission.POST_NOTIFICATIONS) != android.content.pm.PackageManager.PERMISSION_GRANTED &&
            !prefs.getBoolean("quick_notifications_requested", false)) {
            prefs.edit().putBoolean("quick_notifications_requested", true).apply()
            activity.requestPermissions(arrayOf(android.Manifest.permission.POST_NOTIFICATIONS), 311)
        }
        runCatching { QuickService.launchFrom(activity) }
            .onFailure { activity.toast("无法开始后台任务，请在前台重试。") }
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
        if (port.toIntOrNull() !in 1..65535) {
            activity.toast("端口应为 1 到 65535")
            return
        }
        statusJob?.cancel()
        resetWake()
        quickResult = null
        setOnline(false)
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
        if (QuickService.state.value.busy || statusJob?.isActive == true) return
        val host = currentHost()
        val port = currentPort()
        if (host.isBlank()) {
            setOnline(false)
            showNotice(OfflineNotice("请配置台式机", "请填写电脑的局域网 IP 和端口，网络唤醒还需要有线网卡的 MAC 地址。", false))
            return
        }
        statusJob = activity.lifecycleScope.launch {
            val res = withContext(Dispatchers.IO) { runCatching { RemoteClient.fetchStatus(host, port) } }
            res.onSuccess { st ->
                remoteStatus = st
                setOnline(true)
                renderState(st)
            }.onFailure {
                setOnline(false)
                val failure = connectionNotice(it)
                // Even an authorization error confirms the HTTP service responded.
                if (!failure.canWake && wakeMessage != null) resetWake()
                showNotice(wakeMessage ?: failure)
            }
        }
    }

    private fun setOnline(online: Boolean) {
        if (remoteOnline == online && (views.remoteOfflineDeck.visibility == if (online) View.GONE else View.VISIBLE)) return
        remoteOnline = online
        if (!online) quickResult = null
        views.remoteOfflineDeck.visibility = if (online) View.GONE else View.VISIBLE
        views.remoteOnlineWrap.visibility = if (online) View.VISIBLE else View.GONE
        views.remoteTargetDot.background = GradientDrawable().apply {
            shape = GradientDrawable.OVAL
            setColor(Color.parseColor(if (online) P.MINT else "#9CA3AF"))
        }
        if (online) resetWake()
    }

    private fun triggerWol() {
        if (remoteOnline || wakeJob?.isActive == true) return
        val mac = currentMac()
        val host = currentHost()
        if (mac.isBlank()) {
            remoteConfigExpanded = true
            applyConfigVisibility(true)
            activity.toast("请先填写台式机 MAC 地址")
            return
        }
        quickResult = null
        wakeJob = activity.lifecycleScope.launch {
            wakeMessage = OfflineNotice("正在发送唤醒包", "请保持手机连接局域网。", false).also(::showNotice)
            val res = withContext(Dispatchers.IO) { runCatching { WolSender.sendMagicPacket(mac, host) } }
            res.onSuccess {
                val deadline = SystemClock.elapsedRealtime() + 30_000L
                pollOnce()
                while (isActive) {
                    val remaining = deadline - SystemClock.elapsedRealtime()
                    val seconds = ((remaining.coerceAtLeast(0L) + 999) / 1000).toInt()
                    wakeMessage = wakeNotice(seconds).also(::showNotice)
                    if (seconds == 0) break
                    delay(minOf(remaining, 1000L))
                }
            }.onFailure {
                val reason = if (it is IllegalArgumentException) "请检查有线网卡的 MAC 地址。"
                    else "请连接与电脑在同一局域网的 Wi-Fi 后重试。"
                wakeMessage = OfflineNotice("唤醒包发送失败", reason).also(::showNotice)
            }
        }
    }

    private fun renderState(st: RemoteStatus) {
        if (st.running) quickResult = null
        renderQuick()
        val lite = st.mode == "download_proxy"
        val cur = st.nodes.firstOrNull { it.tag == st.selectedTag }
        if (cur != null) {
            views.remoteNodeRegion.text = regionCode(cur.region)
            views.remoteNodeName.text = cur.tag
            val meta = mutableListOf(cur.type.uppercase())
            if (lite) meta.add("HTTP 下载") else if (cur.supportsUdp) meta.add("UDP 候选")
            if (!lite && st.downloadTag.isNotBlank()) meta.add("下载 " + st.downloadTag)
            if (st.locked || st.udpConnections > 0) meta.add("已锁线")
            views.remoteNodeProto.text = meta.joinToString(" · ")
        } else {
            views.remoteNodeRegion.text = "--"
            views.remoteNodeName.text = "未选择节点"
            views.remoteNodeProto.text = "请在下方节点列表中选择"
        }

        views.remoteModeBtn.text = when (st.mode) {
            "global_rule" -> "全局"
            "download_proxy" -> "轻量下载"
            else -> "主机网关"
        }
        views.remoteModeBtn.isEnabled = !st.running
        views.remoteNatBtn.visibility = if (lite) View.GONE else View.VISIBLE

        if (st.running) {
            views.remoteBoostBtn.text = "加速运行中 · 点击停止"
            views.remoteBoostBtn.setTextColor(Color.parseColor(P.BOOST_ON_TEXT))
            views.remoteBoostBtn.background = activity.rippleSurface(P.BOOST_ON_BG, null, "#33FFFFFF", 16f)
        } else {
            views.remoteBoostBtn.text = "按当前线路启动"
            views.remoteBoostBtn.setTextColor(Color.parseColor(P.ON_CYAN))
            views.remoteBoostBtn.background = activity.rippleSurface(P.CYAN, null, "#33FFFFFF", 16f)
        }

        val nat = st.nat
        val udpFailed = !lite && (nat?.supportsUdp == false ||
            (st.healthSource == "stun" && st.healthState == "bad"))
        val udpOK = !lite && !udpFailed && (nat?.supportsUdp == true ||
            (st.healthSource == "stun" && st.rtt > 0L))
        val summary = when {
            lite -> "仅 HTTP"
            udpFailed -> "UDP 未确认"
            udpOK -> "UDP 响应"
            else -> "待检测"
        }
        views.remoteNatVal.text = summary
        views.remoteNatVal.setTextColor(Color.parseColor(when {
            udpFailed -> P.NAT_WARN
            udpOK -> P.NAT_GOOD
            else -> P.CABIN_TEXT
        }))
        views.remoteNatDetail.text = when {
            st.warning.isNotBlank() -> st.warning
            !st.running -> if (lite) "主机使用路由器网关，开启 HTTP 代理" else "实际 NAT 请在主机上测试"
            lite -> if (st.consoleSeen) "已检测到主机代理连接" else "等待主机连接"
            st.healthSource == "stun" -> "主机 UDP ${st.udpConnections} 条 · 探测丢失 ${st.loss}% · 抖动 ${st.jitter} ms"
            else -> nat?.label ?: "点击右上角检测 UDP"
        }
        val selDelay = cur?.let { remoteDelays[it.tag] }
        val delayStr = when {
            !st.running || udpFailed -> "—"
            st.rtt > 0 -> (if (st.healthSource == "stun") "UDP " else "HTTP ") + "${st.rtt} ms"
            nat != null && nat.rttMs > 0 -> "UDP ${nat.rttMs} ms"
            selDelay != null && selDelay >= 0 -> "HTTP $selDelay ms"
            else -> "—"
        }
        views.remoteLatencyVal.text = delayStr
        views.remoteDownVal.text = formatSpeed(st.downBps)

        val orbMode = when {
            isBusyAction -> OrbitalMode.CONNECTING
            !st.running -> OrbitalMode.IDLE
            udpFailed || st.healthState == "bad" -> OrbitalMode.DEGRADED
            else -> OrbitalMode.ACTIVE
        }
        val orbMetric = if (st.running && st.startedAt > 0L) {
            val totalSec = ((System.currentTimeMillis() - st.startedAt) / 1000L).coerceAtLeast(0L)
            OrbitalPhysics.formatElapsedSeconds(totalSec)
        } else if (st.running) {
            "ACTIVE"
        } else {
            "READY"
        }
        val natSummary = if (st.modern && st.running && !st.consoleSeen) "等待接入" else summary
        views.remoteOrbital.setTelemetry(
            throughputNorm = if (st.running) OrbitalPhysics.normalizeThroughput(st.downBps + st.upBps) else 0f,
            locked = st.running && (st.locked || st.udpConnections > 0)
        )
        views.remoteOrbital.setState(
            isActive = st.running,
            title = when (orbMode) {
                OrbitalMode.CONNECTING -> if (st.running) "正在停止…" else "正在加速…"
                OrbitalMode.DEGRADED -> "链路告警"
                OrbitalMode.ACTIVE -> "已开启加速"
                OrbitalMode.IDLE -> "网关待机"
            },
            metric = orbMetric,
            subtitle = "$delayStr · $natSummary",
            mode = orbMode,
            elapsedSinceMs = if (st.running && st.startedAt > 0L) st.startedAt else 0L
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

    private fun toggleBoost(confirmed: RemoteStatus? = null) {
        val st = remoteStatus ?: return
        if (isBusyAction) return
        if (st.running && confirmed == null) {
            GlassDialog.show(activity, "停止加速？", if (st.mode == "download_proxy") "请关闭 Switch 代理，避免下载中断。" else "请先将 Switch 切回日常 Wi-Fi。", "停止", "取消", onConfirm = { toggleBoost(st) })
            return
        }
        if (confirmed != null && (!st.running || st.startedAt != confirmed.startedAt)) return
        isBusyAction = true
        views.remoteBoostBtn.isEnabled = false
        views.remoteOrbital.setState(
            isActive = st.running,
            title = if (st.running) "正在停止…" else "正在连接…",
            metric = "SYNC",
            subtitle = st.nodes.firstOrNull { it.tag == st.selectedTag }?.tag ?: "同步电脑网关",
            mode = OrbitalMode.CONNECTING
        )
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
                remoteStatus?.let(::renderState)
                activity.toast(it.message ?: "操作失败")
            }
        }
    }

    private fun toggleMode() {
        val st = remoteStatus ?: return
        if (st.running) return
        val choices = if (st.modern) arrayOf("console_only", "download_proxy", "global_rule")
            else arrayOf("console_only", "global_rule")
        val labels = if (st.modern) arrayOf("主机网关", "轻量下载 · 仅 HTTP", "全局分流 · 含电脑")
            else arrayOf("仅 Switch", "全局分流 · 含电脑")
        activity.showChoices("接入模式", labels, choices.indexOf(st.mode)) { setMode(choices[it]) }
    }

    private fun setMode(nextMode: String) {
        val host = currentHost()
        val port = currentPort()
        activity.lifecycleScope.launch {
            val res = withContext(Dispatchers.IO) { runCatching { RemoteClient.setMode(host, port, nextMode) } }
            res.onSuccess {
                remoteStatus = it
                renderState(it)
                activity.toast(if (nextMode == "download_proxy") "请使用路由器网关并配置主机代理" else "请关闭主机代理，核对网关与 DNS")
            }.onFailure { activity.toast(it.message ?: "切换失败") }
        }
    }

    private fun selectNode(tag: String, confirmed: Boolean = false) {
        if (remoteStatus?.running == true && !confirmed) {
            GlassDialog.show(activity, "切换主线路？", "可能中断联机或下载。确认选择 $tag 吗？", "切换", "取消", onConfirm = { selectNode(tag, true) })
            return
        }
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
            activity.toast("请先开启加速后再测 UDP")
            return
        }
        views.remoteNatBtn.isEnabled = false
        views.remoteNatBtn.text = "检测中…"
        val host = currentHost()
        val port = currentPort()
        activity.lifecycleScope.launch {
            val res = withContext(Dispatchers.IO) { runCatching { RemoteClient.testNat(host, port) } }
            views.remoteNatBtn.isEnabled = true
            views.remoteNatBtn.text = "测 UDP"
            res.onSuccess {
                remoteStatus = it
                renderState(it)
                activity.toast(if (it.nat?.supportsUdp == true) "已收到 UDP 响应" else "未确认 UDP 可用")
            }.onFailure { activity.toast(it.message ?: "测 UDP 失败") }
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
            views.remoteTestSpeedBtn.text = "测 HTTP"
            activity.toast("已完成 ${targets.size} 个节点的 HTTP 延迟检测")
        }
    }

    private fun watchDownload() {
        val st = remoteStatus ?: return
        if (!remoteOnline || !st.running || st.startedAt <= 0) return
        if (st.downloadWatch || st.idleSeconds > 0) {
            val host = currentHost()
            val port = currentPort()
            if (st.downloadWatch) activity.startService(DownloadWatchService.stopIntent(activity, st.startedAt))
            activity.lifecycleScope.launch {
                val result = withContext(Dispatchers.IO) {
                    runCatching { RemoteClient.cancelIdle(host, port, st.startedAt) }
                }
                activity.toast(if (result.isSuccess) "本次自动停止和睡眠已取消" else "未确认取消，请检查电脑状态")
                pollOnce()
            }
            return
        }
        if (android.os.Build.VERSION.SDK_INT >= 33 &&
            activity.checkSelfPermission(android.Manifest.permission.POST_NOTIFICATIONS) != android.content.pm.PackageManager.PERMISSION_GRANTED) {
            activity.requestPermissions(arrayOf(android.Manifest.permission.POST_NOTIFICATIONS), 315)
            activity.toast("需要倒计时通知权限，允许后请再次点击")
            return
        }
        GlassDialog.show(activity, "仅守候本次轻量下载？", "下载超过 10 MB 后，持续空闲 10 分钟且电脑无人操作，会通知并倒计时 60 秒后睡眠。暂停下载也可能触发，请先保存工作。保持手机联网，最长守候 4 小时。", "开始守候", "取消", onConfirm = {
                runCatching { DownloadWatchService.begin(activity, st.startedAt) }
                    .onFailure { activity.toast("无法开始守候") }
            })
    }

    private fun confirmSleep() {
        val st = remoteStatus ?: return
        if (!remoteOnline || isBusyAction || QuickService.state.value.busy) return
        if (st.quickConfig.isBlank() && st.running) {
            activity.toast("请更新电脑版或先手动停止加速。")
            return
        }
        val title = if (st.running) "停止加速并睡眠" else "让电脑睡眠"
        val tip = if (!st.running) "电脑将进入睡眠，之后可用手机唤醒。" else {
            val step = if (st.mode == "download_proxy") "关闭 Switch 代理" else "将 Switch 切回日常 Wi-Fi"
            "请先保存进度，$step。网络恢复失败时电脑会保持开机。"
        }
        GlassDialog.show(activity, title, tip, "确认", "取消", onConfirm = {
                if (st.quickConfig.isBlank()) sendPowerAction("sleep", "已发送睡眠请求")
                else sendPowerAction("stop-and-sleep", "已发送睡眠请求", st.startedAt)
            })
    }

    private fun confirmPower(title: String, msg: String, action: String) {
        GlassDialog.show(activity, title, msg, "确认", "取消", onConfirm = {
                sendPowerAction(action, "已发送指令：$title")
            })
    }

    private fun sendPowerAction(action: String, okToast: String, startedAt: Long? = null) {
        val host = currentHost()
        val port = currentPort()
        activity.lifecycleScope.launch {
            val res = withContext(Dispatchers.IO) { runCatching { RemoteClient.sendPower(host, port, action, startedAt) } }
            res.onSuccess { activity.toast(okToast) }
                .onFailure { activity.toast(it.message ?: "电源指令发送失败") }
        }
    }
}
