package com.winkvpn.android

import android.app.*
import android.content.Context
import android.content.Intent
import android.os.IBinder
import kotlinx.coroutines.*
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow

internal data class QuickState(val message: String = "", val busy: Boolean = false, val cancellable: Boolean = false)

// The service owns a single user-initiated run. Recreating the screen never replays it.
class QuickService : Service() {
    private val scope = MainScope()
    private var task: Job? = null
    private val manager by lazy { getSystemService(NotificationManager::class.java) }

    companion object {
        private const val CHANNEL = "switch_quick"
        private const val ID = 311
        private const val CANCEL = "cancel"
        private val current = MutableStateFlow(QuickState())
        internal val state = current.asStateFlow()
        fun launchFrom(context: Context) {
            context.startForegroundService(Intent(context, QuickService::class.java))
        }
        fun cancelFrom(context: Context) {
            context.startService(Intent(context, QuickService::class.java).setAction(CANCEL))
        }
    }

    override fun onBind(intent: Intent?): IBinder? = null

    private fun notification(state: QuickState): Notification {
        val flags = PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        val open = PendingIntent.getActivity(this, ID, Intent(this, MainActivity::class.java)
            .addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP).putExtra("remote", true), flags)
        val builder = Notification.Builder(this, CHANNEL)
            .setSmallIcon(android.R.drawable.stat_sys_download_done)
            .setContentTitle("WinkVPN · Switch 加速")
            .setContentText(state.message).setStyle(Notification.BigTextStyle().bigText(state.message))
            .setOnlyAlertOnce(true).setOngoing(state.busy).setAutoCancel(!state.busy).setContentIntent(open)
        if (state.cancellable) {
            val cancel = PendingIntent.getService(this, ID, Intent(this, QuickService::class.java).setAction(CANCEL), flags)
            builder.addAction(Notification.Action.Builder(null, "取消自动启动", cancel).build())
        }
        return builder.build()
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == CANCEL) {
            if (current.value.cancellable) task?.cancel()
            if (task == null) stopSelf()
            return START_NOT_STICKY
        }
        if (task != null) return START_NOT_STICKY
        manager.createNotificationChannel(NotificationChannel(CHANNEL, "一键加速", NotificationManager.IMPORTANCE_LOW))
        manager.cancel(ID + 1)
        current.value = QuickState("正在连接电脑", true, true)
        startForeground(ID, notification(current.value))
        val p = getSharedPreferences("winkvpn", MODE_PRIVATE)
        val host = p.getString("pc_ip", "").orEmpty()
        val port = p.getString("pc_port", "")?.toIntOrNull() ?: 17890
        val mac = p.getString("pc_mac", "").orEmpty()
        task = scope.launch {
            val message = try {
                check(host.isNotBlank()) { "请先在遥控电脑页配置连接。" }
                val result = withTimeout(155_000L) {
                    quickBoost(RemoteClient.quickTarget(host, port, mac)) { text, canCancel ->
                        current.value = QuickState(text, true, canCancel)
                        manager.notify(ID, notification(current.value))
                    }
                }
                "加速运行中 · ${result.selectedTag}"
            } catch (_: TimeoutCancellationException) {
                "连接超时，请核对电脑端状态。"
            } catch (_: CancellationException) {
                "已取消自动启动。"
            } catch (e: Exception) {
                when {
                    e is RemoteHttpException && e.code == 403 -> connectionNotice(e).hint
                    e is java.io.IOException -> "连接中断，请核对当前状态后重试。"
                    else -> e.message ?: "智能加速未完成。"
                }
            }
            current.value = QuickState(message)
            stopForeground(STOP_FOREGROUND_REMOVE)
            manager.notify(ID + 1, notification(current.value))
            task = null
            stopSelf()
        }
        return START_NOT_STICKY
    }

    override fun onDestroy() {
        scope.cancel()
        if (current.value.busy) current.value = QuickState("任务中断，请检查电脑状态。")
        super.onDestroy()
    }
}
