package com.winkvpn.android

import kotlinx.coroutines.delay
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetAddress
import java.net.NetworkInterface

object WolSender {

    fun parseMac(raw: String): ByteArray {
        val hex = raw.trim().replace(":", "").replace("-", "").replace(".", "")
        require(hex.matches(Regex("[0-9a-fA-F]{12}"))) { "无效的 MAC 地址格式" }
        return ByteArray(6) { i ->
            hex.substring(i * 2, i * 2 + 2).toInt(16).toByte()
        }
    }

    internal fun magicPacket(macStr: String): ByteArray {
        val mac = parseMac(macStr)
        val packet = ByteArray(102)
        for (i in 0 until 6) packet[i] = 0xFF.toByte()
        for (i in 0 until 16) {
            System.arraycopy(mac, 0, packet, 6 + i * 6, 6)
        }

        return packet
    }

    internal data class Lan(val local: Inet4Address, val broadcast: Inet4Address, val prefix: Int)

    private fun localNetworks(): List<Lan> = runCatching {
        NetworkInterface.getNetworkInterfaces()?.toList().orEmpty()
            .filter { it.isUp && !it.isLoopback }
            .flatMap { it.interfaceAddresses }
            .mapNotNull {
                val local = it.address as? Inet4Address ?: return@mapNotNull null
                val broadcast = it.broadcast as? Inet4Address ?: return@mapNotNull null
                Lan(local, broadcast, it.networkPrefixLength.toInt())
            }
    }.getOrDefault(emptyList())

    private fun Inet4Address.asInt() = address.fold(0) { acc, b -> (acc shl 8) or (b.toInt() and 255) }

    internal fun destinations(host: String, networks: List<Lan>): Set<InetAddress> {
        val targets = linkedSetOf(InetAddress.getByName("255.255.255.255"))
        val octets = host.trim().split('.')
        if (octets.size != 4 || octets.any { it.toIntOrNull() !in 0..255 }) return targets
        val pc = InetAddress.getByAddress(octets.map { it.toInt().toByte() }.toByteArray()) as Inet4Address
        val lan = networks.filter {
            it.prefix in 1..30 && (pc.asInt() xor it.local.asInt()) ushr (32 - it.prefix) == 0
        }.maxByOrNull { it.prefix }
        if (lan != null) {
            targets.add(lan.broadcast)
            // Some access points suppress Wi-Fi broadcasts. Unicast also works while ARP is cached.
            targets.add(pc)
        } else if (networks.isEmpty() && pc.isSiteLocalAddress) {
            // Some Android builds hide interface addresses. Preserve the legacy /24 fallback.
            targets.add(InetAddress.getByAddress(pc.address.apply { this[3] = 0xff.toByte() }))
        }
        return targets
    }

    suspend fun sendMagicPacket(macStr: String, pcIpHint: String = "") {
        val packet = magicPacket(macStr)
        val targets = destinations(pcIpHint, localNetworks())
        DatagramSocket().use { sock ->
            sock.broadcast = true
            var sent = false
            var lastError: IOException? = null
            repeat(3) { round ->
                if (round > 0) delay(250)
                for (addr in targets) {
                    for (port in intArrayOf(9, 7)) {
                        try {
                            sock.send(DatagramPacket(packet, packet.size, addr, port))
                            sent = true
                        } catch (error: IOException) {
                            lastError = error
                        }
                    }
                }
            }
            if (!sent) throw IOException("唤醒包发送失败", lastError)
        }
    }
}
