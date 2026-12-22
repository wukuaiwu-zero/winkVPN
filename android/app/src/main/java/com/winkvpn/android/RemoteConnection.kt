package com.winkvpn.android

import java.net.ConnectException
import java.net.HttpURLConnection

internal class RemoteHttpException(val code: Int, message: String) : IllegalStateException(message)
internal class InvalidStatusResponse : IllegalStateException("未收到 WinkVPN 状态")

internal data class OfflineNotice(val title: String, val hint: String, val canWake: Boolean = true)

internal fun connectionNotice(error: Throwable): OfflineNotice = when {
    error is RemoteHttpException && error.code == HttpURLConnection.HTTP_FORBIDDEN ->
        OfflineNotice("电脑已响应，请检查授权", "请在电脑版 WinkVPN 的「手机遥控」中核对并允许这部手机的 IP。授权后会自动连接。", false)
    error is InvalidStatusResponse || error is RemoteHttpException ->
        OfflineNotice("电脑端响应异常", "请检查 IP 和端口是否指向电脑版 WinkVPN。", false)
    error is ConnectException ->
        OfflineNotice("无法连接电脑版 WinkVPN", "如果电脑已开机，请打开 WinkVPN 并保持托盘运行，检查 IP 和端口。电脑睡眠时可尝试唤醒。")
    else ->
        OfflineNotice("尚未连接台式机", "请确认手机与电脑在同一局域网，电脑版 WinkVPN 正在运行。电脑睡眠时可尝试唤醒。")
}

// A successful UDP send says nothing about the computer's power state.
internal fun wakeNotice(secondsLeft: Int): OfflineNotice =
    if (secondsLeft > 0) {
        OfflineNotice("已发送唤醒包", "正在等待电脑版 WinkVPN 响应，还剩 ${secondsLeft} 秒。", false)
    } else {
        OfflineNotice("未收到电脑端响应", "电脑已醒？请启动 WinkVPN 并检查手机授权。仍在睡眠？请检查网线、网卡和 BIOS 网络唤醒设置。")
    }
