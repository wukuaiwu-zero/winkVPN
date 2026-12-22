package com.winkvpn.android

import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withTimeoutOrNull
import java.io.IOException

internal fun RemoteStatus.candidates(): List<String> {
    val eligible = nodes.filter { it.tag.isNotBlank() && (mode == "download_proxy" || it.supportsUdp) }
    val ordered = eligible.sortedBy {
        when {
            it.tag == selectedTag -> 0
            it.tag in favorites -> 1
            it.category == "gaming" && mode != "download_proxy" -> 2
            else -> 3
        }
    }
    // Keep the current route and favorites, then try different regions before filling gaps.
    val priority = ordered.filter { it.tag == selectedTag || it.tag in favorites }
    return (priority + ordered.distinctBy { it.region } + ordered).map { it.tag }.distinct().take(6)
}

internal interface QuickTarget {
    suspend fun status(): RemoteStatus
    suspend fun wake()
    suspend fun recommend(scene: String, tags: List<String>): String
    suspend fun start(snapshot: RemoteStatus, tag: String): RemoteStatus
}

internal suspend fun quickBoost(
    target: QuickTarget,
    waitMillis: Long = 45_000L,
    retryMillis: Long = 1_500L,
    progress: (message: String, cancellable: Boolean) -> Unit
): RemoteStatus {
    // Only connectivity failures can justify WOL. In particular, a 403 means the PC is awake.
    suspend fun checkComputer() = try {
        target.status()
    } catch (_: IOException) {
        null
    }

    progress("正在连接电脑版 WinkVPN", true)
    val snapshot = checkComputer() ?: run {
        progress("正在发送局域网唤醒包", true)
        target.wake()
        progress("已发送唤醒包，等待电脑响应，最多 ${(waitMillis + 999) / 1000} 秒", true)
        withTimeoutOrNull(waitMillis) {
            var result: RemoteStatus? = null
            while (result == null) {
                delay(retryMillis)
                result = checkComputer()
            }
            result
        } ?: error("电脑未响应。请检查电脑版是否运行、手机 Wi-Fi 和电脑地址。")
    }
    if (snapshot.running) return snapshot
    check(snapshot.quickConfig.isNotBlank()) { "请先更新电脑版 WinkVPN，再使用智能加速。" }
    val tags = snapshot.candidates()
    val download = snapshot.mode == "download_proxy"
    check(tags.isNotEmpty()) { if (download) "请先导入订阅。" else "没有支持 UDP 的联机线路，请检查订阅。" }
    val method = if (download) "HTTP 下载" else "UDP 联机"
    progress("正在评估 ${tags.size} 条 ${method}线路，预计需要 10–60 秒", true)
    val best = target.recommend(if (download) "download" else "game", tags)
    currentCoroutineContext().ensureActive()
    check(best in tags) { "没有测通合适的线路，已保留原线路。可手动选择后启动。" }
    progress("已选中 $best，正在启动加速", false)
    return target.start(snapshot, best).also { check(it.running) { "未确认加速已启动，请查看电脑端状态。" } }
}
