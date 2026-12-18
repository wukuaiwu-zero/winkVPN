package com.winkvpn.android

import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.NetworkInterface

object WolSender {

    fun parseMac(raw: String): ByteArray {
        val hex = raw.trim().replace(":", "").replace("-", "").replace(".", "")
        require(hex.length == 12) { "无效 MAC 地址格式，示例: AA:BB:CC:DD:EE:FF" }
        return ByteArray(6) { i ->
            hex.substring(i * 2, i * 2 + 2).toInt(16).toByte()
        }
    }

    fun sendMagicPacket(macStr: String, pcIpHint: String = "") {
        val mac = parseMac(macStr)
        val packet = ByteArray(102)
        for (i in 0 until 6) packet[i] = 0xFF.toByte()
        for (i in 0 until 16) {
            System.arraycopy(mac, 0, packet, 6 + i * 6, 6)
        }

        val targets = linkedSetOf("255.255.255.255")
        val hintParts = pcIpHint.trim().split(".")
        if (hintParts.size == 4) {
            targets.add("${hintParts[0]}.${hintParts[1]}.${hintParts[2]}.255")
        }

        runCatching {
            val ifaces = NetworkInterface.getNetworkInterfaces()
            while (ifaces != null && ifaces.hasMoreElements()) {
                val iface = ifaces.nextElement()
                if (!iface.isUp || iface.isLoopback) continue
                for (ia in iface.interfaceAddresses) {
                    val bcast = ia.broadcast ?: continue
                    targets.add(bcast.hostAddress ?: continue)
                }
            }
        }

        DatagramSocket().use { sock ->
            sock.broadcast = true
            for (host in targets) {
                val addr = runCatching { InetAddress.getByName(host) }.getOrNull() ?: continue
                for (port in intArrayOf(9, 7)) {
                    runCatching {
                        sock.send(DatagramPacket(packet, packet.size, addr, port))
                    }
                }
            }
        }
    }
}
