package com.winkvpn.android

import android.app.*
import android.content.Context
import android.content.Intent
import android.os.IBinder
import kotlinx.coroutines.*

// A user arms this service for one specific light-download session.
class DownloadWatchService : Service() {
    private val manager by lazy { getSystemService(NotificationManager::class.java) }
    private val scope = MainScope()
    private var job: Job? = null
    private var watching = 0L
    private var cancelled = false
    companion object {
        const val CHANNEL = "download_watch"
        const val ID = 315
        fun begin(ctx: Context, session: Long) {
            ctx.startForegroundService(Intent(ctx, DownloadWatchService::class.java).putExtra("session", session))
        }
        fun stopIntent(ctx: Context, session: Long) =
            Intent(ctx, DownloadWatchService::class.java).setAction("cancel").putExtra("session", session)
    }

    override fun onBind(intent: Intent?): IBinder? = null

    private fun notification(message: String, ongoing: Boolean): Notification {
        val flags = PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        val open = PendingIntent.getActivity(this, ID, Intent(this, MainActivity::class.java)
            .addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP).putExtra("remote", true), flags)
        val builder = Notification.Builder(this, CHANNEL)
            .setSmallIcon(android.R.drawable.stat_sys_download_done).setContentTitle("WinkVPN · 下载守候")
            .setContentText(message).setStyle(Notification.BigTextStyle().bigText(message))
            .setOnlyAlertOnce(true).setContentIntent(open).setOngoing(ongoing).setAutoCancel(!ongoing)
        if (ongoing) {
            val stop = PendingIntent.getService(this, ID, stopIntent(this, watching), flags)
            builder.addAction(Notification.Action.Builder(null, "取消睡眠", stop).build())
            builder.setDeleteIntent(stop)
        }
        return builder.build()
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val session = intent?.getLongExtra("session", 0L) ?: 0L
        if (intent?.action == "cancel" || session <= 0) {
            if (session == watching) { cancelled = true; job?.cancel() }
            if (job == null) stopSelf()
            return START_NOT_STICKY
        }
        if (job != null) return START_NOT_STICKY
        watching = session
        cancelled = false
        manager.createNotificationChannel(NotificationChannel(CHANNEL, "下载结束前倒计时", NotificationManager.IMPORTANCE_DEFAULT))
        manager.cancel(ID + 1)
        startForeground(ID, notification("正在确认本次下载", true))
        val p = getSharedPreferences("winkvpn", MODE_PRIVATE)
        val host = p.getString("pc_ip", "").orEmpty()
        val port = p.getString("pc_port", "")?.toIntOrNull() ?: 17890
        job = scope.launch {
            var message = "本次守候已结束，请查看电脑状态。"
            try {
                withTimeout(4 * 60 * 60 * 1000L) {
                    var arm = true
                    var countdown = false
                    while (isActive) {
                        check(manager.areNotificationsEnabled() &&
                            manager.getNotificationChannel(CHANNEL)?.importance != NotificationManager.IMPORTANCE_NONE) {
                            "请允许下载守候通知后重试。"
                        }
                        val left = withContext(Dispatchers.IO) {
                            RemoteClient.watchDownload(host, port, session, arm, countdown)
                        }
                        arm = false
                        val text = if (left > 0) "主机已空闲，约 $left 秒后停止加速并睡眠。点击下方可取消。"
                            else "等待下载流量结束 · 电脑使用中或连接异常时不会睡眠"
                        val next = notification(text, true)
                        if (!countdown && left > 0) manager.notify(ID + 1, notification(text, true))
                        if (left == 0) manager.cancel(ID + 1)
                        else if (countdown) manager.notify(ID + 1, next)
                        manager.notify(ID, next)
                        countdown = left > 0
                        delay(if (countdown) 4000L else 8000L)
                    }
                }
            } catch (_: TimeoutCancellationException) {
                message = "已到 4 小时守候上限，已结束本次守候。"
            } catch (_: CancellationException) {
                message = "已取消下载守候。"
            } catch (error: Exception) {
                message = if (error is IllegalStateException) error.message ?: message else "电脑已断开，守候已结束。"
            } finally {
                if (cancelled || isActive) withContext(NonCancellable + Dispatchers.IO) {
                    runCatching { RemoteClient.cancelIdle(host, port, session) }
                }
                manager.cancel(ID + 1)
                stopForeground(STOP_FOREGROUND_REMOVE)
                manager.notify(ID + 2, notification(message, false))
                job = null
                stopSelf()
            }
        }
        return START_NOT_STICKY
    }

    override fun onDestroy() { scope.cancel(); super.onDestroy() }
}
