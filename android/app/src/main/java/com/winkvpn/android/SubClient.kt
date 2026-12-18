package com.winkvpn.android

import org.json.JSONArray
import org.json.JSONObject
import java.net.HttpURLConnection
import java.net.URL

data class SubNode(
    val tag: String,
    val type: String,
    val outbound: JSONObject
) {
    override fun toString(): String = "[$type] $tag"
}

object SubClient {
    private val SKIP_TYPES = setOf("selector", "urltest", "direct", "block", "dns")

    fun fetchNodes(subUrl: String): List<SubNode> {
        val url = URL(subUrl.trim())
        val conn = (url.openConnection() as HttpURLConnection).apply {
            requestMethod = "GET"
            connectTimeout = 15000
            readTimeout = 20000
            setRequestProperty("User-Agent", "sing-box/1.12.0")
        }
        val code = conn.responseCode
        if (code !in 200..299) {
            throw IllegalStateException("拉取订阅失败 HTTP $code")
        }
        val body = conn.inputStream.bufferedReader(Charsets.UTF_8).use { it.readText() }
        val root = JSONObject(body)
        val arr = root.optJSONArray("outbounds")
            ?: throw IllegalStateException("当前订阅未返回 sing-box JSON，请使用电脑端或确认订阅支持 sing-box 格式")

        val nodes = mutableListOf<SubNode>()
        for (i in 0 until arr.length()) {
            val ob = arr.optJSONObject(i) ?: continue
            val type = ob.optString("type")
            val tag = ob.optString("tag")
            if (type.isBlank() || tag.isBlank() || type in SKIP_TYPES) continue
            nodes.add(SubNode(tag = tag, type = type, outbound = ob))
        }
        if (nodes.isEmpty()) {
            throw IllegalStateException("订阅中未找到可用节点")
        }
        return nodes
    }

    fun buildMixedProxyConfig(nodes: List<SubNode>, selectedTag: String, proxyPort: Int = 17891): String {
        val tags = JSONArray()
        val outbounds = JSONArray()

        val validSelected = nodes.firstOrNull { it.tag == selectedTag }?.tag ?: nodes.first().tag
        nodes.forEach { tags.put(it.tag) }

        outbounds.put(JSONObject().apply {
            put("type", "selector")
            put("tag", "proxy")
            put("outbounds", tags)
            put("default", validSelected)
        })
        nodes.forEach { outbounds.put(it.outbound) }
        outbounds.put(JSONObject().apply {
            put("type", "direct")
            put("tag", "direct")
        })

        val domesticSuffixes = JSONArray(
            listOf(".cn", ".qq.com", ".alicdn.com", ".taobao.com", ".jd.com", ".baidu.com", ".163.com", ".bilibili.com", ".mi.com", ".xiaomi.com")
        )

        val cfg = JSONObject().apply {
            put("log", JSONObject().apply {
                put("level", "info")
                put("timestamp", true)
            })
            put("dns", JSONObject().apply {
                put("servers", JSONArray().apply {
                    put(JSONObject().apply {
                        put("tag", "dns_remote")
                        put("type", "https")
                        put("server", "1.1.1.1")
                        put("detour", "proxy")
                    })
                    put(JSONObject().apply {
                        put("tag", "dns_local")
                        put("type", "udp")
                        put("server", "223.5.5.5")
                    })
                })
                put("rules", JSONArray().apply {
                    put(JSONObject().apply {
                        put("domain_suffix", domesticSuffixes)
                        put("server", "dns_local")
                    })
                })
                put("final", "dns_remote")
                put("strategy", "ipv4_only")
            })
            put("inbounds", JSONArray().apply {
                put(JSONObject().apply {
                    put("type", "mixed")
                    put("tag", "mixed-in")
                    put("listen", "0.0.0.0")
                    put("listen_port", proxyPort)
                })
            })
            put("outbounds", outbounds)
            put("route", JSONObject().apply {
                put("rules", JSONArray().apply {
                    put(JSONObject().apply { put("action", "sniff") })
                    put(JSONObject().apply {
                        put("ip_is_private", true)
                        put("outbound", "direct")
                    })
                    put(JSONObject().apply {
                        put("domain_suffix", domesticSuffixes)
                        put("outbound", "direct")
                    })
                })
                put("final", "proxy")
                put("default_domain_resolver", "dns_local")
            })
        }
        return cfg.toString(2)
    }
}
