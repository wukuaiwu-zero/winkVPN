package com.winkvpn.android

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.io.OutputStreamWriter
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLEncoder

data class RemoteNode(
    val tag: String,
    val type: String,
    val supportsUdp: Boolean,
    val category: String,
    val region: String,
    val tags: List<String>
)

data class RemoteNAT(
    val natType: String,
    val label: String,
    val supportsUdp: Boolean,
    val rttMs: Long,
    val detail: String
)

data class RemoteStatus(
    val running: Boolean,
    val startedAt: Long = 0L,
    val selectedTag: String,
    val mode: String,
    val nodes: List<RemoteNode>,
    val upBps: Long,
    val downBps: Long,
    val pcIp: String,
    val suggestedNsIp: String,
    val nat: RemoteNAT?,
    val modern: Boolean = false,
    val udpConnections: Int = 0,
    val healthSource: String = "",
    val healthState: String = "",
    val rtt: Long = 0L,
    val loss: Double = 0.0,
    val jitter: Long = 0L,
    val consoleSeen: Boolean = false,
    val locked: Boolean = false,
    val warning: String = "",
    val downloadTag: String = "",
    val quickConfig: String = "",
    val learnedTag: String = "",
    val downloadWatch: Boolean = false,
    val idleSeconds: Int = 0,
    val favorites: Set<String> = emptySet()
)

object RemoteClient {

    internal fun quickTarget(host: String, port: Int, mac: String) = object : QuickTarget {
        override suspend fun status() = withContext(Dispatchers.IO) { fetchStatus(host, port) }

        override suspend fun wake() = withContext(Dispatchers.IO) {
            check(mac.isNotBlank()) { "请先配置电脑的有线网卡 MAC 地址。" }
            WolSender.sendMagicPacket(mac, host)
        }

        override suspend fun recommend(scene: String, tags: List<String>) = withContext(Dispatchers.IO) {
            val body = JSONObject().put("scene", scene).put("tags", JSONArray(tags)).put("quick", true)
            requestJson(host, port, "POST", "/api/node/smart-select", body, 75_000).optString("best")
        }

        override suspend fun start(snapshot: RemoteStatus, tag: String) = withContext(Dispatchers.IO) {
            val body = JSONObject().put("expected", JSONObject(snapshot.quickConfig)).put("tag", tag)
            parseStatus(requestJson(host, port, "POST", "/api/boost/quick-start", body, 25_000))
        }
    }

    fun fetchStatus(host: String, port: Int): RemoteStatus {
        val root = requestJson(host, port, "GET", "/api/status", null, readTimeout = 4000)
        if (root.opt("running") !is Boolean || (!root.has("mode") && !root.has("nodes"))) {
            throw InvalidStatusResponse()
        }
        return parseStatus(root)
    }

    fun startBoost(host: String, port: Int): RemoteStatus {
        val root = requestJson(host, port, "POST", "/api/boost/start", JSONObject(), readTimeout = 25000)
        return parseStatus(root)
    }

    fun stopBoost(host: String, port: Int): RemoteStatus {
        val root = requestJson(host, port, "POST", "/api/boost/stop", JSONObject(), readTimeout = 8000)
        return parseStatus(root)
    }

    fun selectNode(host: String, port: Int, tag: String): RemoteStatus {
        val body = JSONObject().put("tag", tag)
        val root = requestJson(host, port, "POST", "/api/node/select", body, readTimeout = 8000)
        return parseStatus(root)
    }

    fun testDelay(host: String, port: Int, tag: String): Int {
        val encoded = URLEncoder.encode(tag, "UTF-8")
        val root = requestJson(host, port, "GET", "/api/node/test-delay?tag=$encoded", null, readTimeout = 9000)
        return root.optInt("delay_ms", -1)
    }

    fun testNat(host: String, port: Int): RemoteStatus {
        val root = requestJson(host, port, "POST", "/api/node/test-nat", JSONObject(), readTimeout = 12000)
        return parseStatus(root)
    }

    fun setMode(host: String, port: Int, mode: String): RemoteStatus {
        val body = JSONObject().put("mode", mode)
        val root = requestJson(host, port, "POST", "/api/settings", body, readTimeout = 6000)
        return parseStatus(root)
    }

    fun watchDownload(host: String, port: Int, session: Long, arm: Boolean, notified: Boolean): Int {
        val body = JSONObject().put("started_at", session).put("arm", arm).put("notified", notified)
        val response = requestJson(host, port, "POST", "/api/automation/download", body, 5000)
        check(response.has("idle_seconds")) { "请更新电脑版后重试。" }
        return response.getInt("idle_seconds")
    }

    fun cancelIdle(host: String, port: Int, session: Long) {
        requestJson(host, port, "POST", "/api/automation/cancel", JSONObject().put("started_at", session), 5000)
    }

    fun sendPower(host: String, port: Int, action: String, startedAt: Long? = null) {
        val body = JSONObject().put("action", action)
        if (startedAt != null) body.put("started_at", startedAt)
        requestJson(host, port, "POST", "/api/power", body, readTimeout = if (startedAt == null) 6000 else 20_000)
    }

    private fun requestJson(
        host: String,
        port: Int,
        method: String,
        path: String,
        body: JSONObject?,
        readTimeout: Int
    ): JSONObject {
        val url = URL("http://${host.trim()}:$port$path")
        val conn = (url.openConnection() as HttpURLConnection).apply {
            requestMethod = method
            connectTimeout = 2500
            this.readTimeout = readTimeout
            setRequestProperty("Accept", "application/json")
            if (body != null) {
                doOutput = true
                setRequestProperty("Content-Type", "application/json; charset=utf-8")
            }
        }
        try {
            if (body != null) {
                OutputStreamWriter(conn.outputStream, Charsets.UTF_8).use { writer ->
                    writer.write(body.toString())
                    writer.flush()
                }
            }
            val code = conn.responseCode
            val stream = if (code in 200..299) conn.inputStream else conn.errorStream
            val text = stream?.bufferedReader(Charsets.UTF_8)?.use { it.readText() }.orEmpty()
            val obj = runCatching { JSONObject(text) }.getOrNull()
            if (code !in 200..299) {
                val errMsg = obj?.optString("error").orEmpty().ifBlank { "请求失败 (HTTP $code)" }
                throw RemoteHttpException(code, errMsg)
            }
            return obj ?: JSONObject()
        } finally {
            conn.disconnect()
        }
    }

    private fun parseStatus(root: JSONObject): RemoteStatus {
        val nodesArr = root.optJSONArray("nodes") ?: JSONArray()
        val nodes = mutableListOf<RemoteNode>()
        for (i in 0 until nodesArr.length()) {
            val n = nodesArr.optJSONObject(i) ?: continue
            val tagsArr = n.optJSONArray("tags")
            val tags = mutableListOf<String>()
            if (tagsArr != null) {
                for (j in 0 until tagsArr.length()) {
                    val t = tagsArr.optString(j)
                    if (t.isNotBlank()) tags.add(t)
                }
            }
            nodes.add(
                RemoteNode(
                    tag = n.optString("tag"),
                    type = n.optString("type"),
                    supportsUdp = n.optBoolean("supports_udp", false),
                    category = n.optString("category"),
                    region = n.optString("region"),
                    tags = tags
                )
            )
        }

        val modern = root.has("link")
        val console = root.optJSONObject("console")
        val trafficObj = if (modern) console else root.optJSONObject("traffic")
        val health = root.optJSONObject("health")
        val conflicts = root.optJSONArray("conflicts")
        val warning = (0 until (conflicts?.length() ?: 0))
            .mapNotNull { conflicts?.optJSONObject(it) }
            .firstOrNull { it.optString("level") == "block" }?.optString("reason").orEmpty()
        val netObj = root.optJSONObject("net")
        val natObj = root.optJSONObject("nat")
        val nat = if (natObj != null && natObj.optString("nat_type").isNotBlank()) {
            RemoteNAT(
                natType = natObj.optString("nat_type"),
                label = natObj.optString("label"),
                supportsUdp = natObj.optBoolean("supports_udp", false),
                rttMs = natObj.optLong("rtt_ms", 0L),
                detail = natObj.optString("detail")
            )
        } else {
            null
        }

        val favorites = root.optJSONArray("favorites")
        return RemoteStatus(
            downloadWatch = root.optBoolean("download_watch"),
            idleSeconds = root.optInt("idle_seconds"),
            learnedTag = root.optJSONObject("learned")?.optString(
                if (root.optString("mode") == "download_proxy") "download" else "game"
            ).orEmpty(),
            quickConfig = root.optJSONObject("quick_config")?.toString().orEmpty(),
            favorites = (0 until (favorites?.length() ?: 0)).mapNotNull { favorites?.optString(it) }.toSet(),
            running = root.optBoolean("running", false),
            startedAt = root.optLong("started_at", 0L),
            selectedTag = root.optString("selected_tag"),
            mode = root.optString("mode", "console_only"),
            nodes = nodes,
            upBps = trafficObj?.optLong("up_bps", 0L) ?: 0L,
            downBps = trafficObj?.optLong("down_bps", 0L) ?: 0L,
            pcIp = netObj?.optString("pc_ip").orEmpty(),
            suggestedNsIp = netObj?.optString("suggested_ns_ip").orEmpty(),
            modern = modern,
            udpConnections = console?.optInt("udp") ?: 0,
            consoleSeen = console?.optBoolean("seen") == true,
            healthSource = health?.optString("source").orEmpty(),
            healthState = health?.optString("state").orEmpty(),
            rtt = health?.optLong("rtt_ms") ?: 0L,
            loss = health?.optDouble("loss_rate", 0.0) ?: 0.0,
            jitter = health?.optLong("jitter_ms") ?: 0L,
            locked = root.optBoolean("line_locked"),
            warning = warning.ifBlank { root.optString("failover_note") },
            downloadTag = if (root.optBoolean("split_download") && root.optString("scene_preset") != "global")
                root.optString("download_tag") else "",
            nat = nat
        )
    }
}
