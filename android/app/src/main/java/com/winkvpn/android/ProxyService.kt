package com.winkvpn.android

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.os.Build
import android.os.IBinder
import androidx.core.app.NotificationCompat
import java.io.File

class ProxyService : Service() {

    companion object {
        const val ACTION_START = "com.winkvpn.android.START_PROXY"
        const val ACTION_STOP = "com.winkvpn.android.STOP_PROXY"
        const val EXTRA_CONFIG_PATH = "config_path"
        const val EXTRA_NODE_TAG = "node_tag"
        private const val CHANNEL_ID = "winkvpn_proxy"
        private const val NOTIF_ID = 101

        @Volatile
        var isRunning: Boolean = false
            private set

        @Volatile
        var startedAtMs: Long = 0L
            private set

        @Volatile
        var lastError: String? = null
            private set
    }

    private var process: Process? = null

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ACTION_STOP -> {
                stopCore()
                stopForeground(STOP_FOREGROUND_REMOVE)
                stopSelf()
                return START_NOT_STICKY
            }
            ACTION_START -> {
                val cfgPath = intent.getStringExtra(EXTRA_CONFIG_PATH).orEmpty()
                val nodeTag = intent.getStringExtra(EXTRA_NODE_TAG).orEmpty()
                ensureChannel()
                startForeground(NOTIF_ID, buildNotification("正在运行: $nodeTag (端口 17891)"))
                startCore(cfgPath)
            }
        }
        return START_STICKY
    }

    override fun onDestroy() {
        stopCore()
        super.onDestroy()
    }

    private fun startCore(cfgPath: String) {
        stopCore()
        lastError = null

        val binFile = File(applicationInfo.nativeLibraryDir, "libwinkbox.so")
        if (!binFile.exists()) {
            lastError = "未打包内核 libwinkbox.so，请先运行 android/scripts/prepare-core.sh"
            isRunning = false
            return
        }

        runCatching {
            val pb = ProcessBuilder(binFile.absolutePath, "run", "-c", cfgPath)
            pb.directory(filesDir)
            pb.redirectErrorStream(true)
            val proc = pb.start()
            process = proc
            isRunning = true
            startedAtMs = System.currentTimeMillis()

            Thread {
                runCatching {
                    proc.inputStream.bufferedReader().forEachLine { line ->
                        if (line.contains("FATAL", ignoreCase = true) || line.contains("ERROR", ignoreCase = true)) {
                            lastError = line
                        }
                    }
                }
                proc.waitFor()
                if (process == proc) {
                    isRunning = false
                    startedAtMs = 0L
                }
            }.start()
        }.onFailure {
            lastError = it.message ?: "启动内核失败"
            isRunning = false
        }
    }

    private fun stopCore() {
        process?.destroy()
        process = null
        isRunning = false
        startedAtMs = 0L
    }

    private fun ensureChannel() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val nm = getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
            val ch = NotificationChannel(CHANNEL_ID, "WinkVPN 手机代理", NotificationManager.IMPORTANCE_LOW)
            nm.createNotificationChannel(ch)
        }
    }

    private fun buildNotification(text: String): Notification {
        val openIntent = PendingIntent.getActivity(
            this,
            0,
            Intent(this, MainActivity::class.java),
            PendingIntent.FLAG_IMMUTABLE
        )
        return NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(android.R.drawable.stat_sys_upload_done)
            .setContentTitle("WinkVPN · eShop 下载代理")
            .setContentText(text)
            .setContentIntent(openIntent)
            .setOngoing(true)
            .build()
    }
}
