package com.winkvpn.android

import java.net.ConnectException
import java.net.Inet4Address
import java.net.InetAddress
import java.net.SocketTimeoutException
import org.junit.Assert.*
import org.junit.Test

class WakeTest {
    private fun ip(address: String) = InetAddress.getByName(address) as Inet4Address

    @Test fun magicPacketRepeatsTheMacSixteenTimes() {
        val mac = byteArrayOf(0x04, 0x76, 0x16, 0x43, 0x98.toByte(), 0xa2.toByte())
        val expected = ByteArray(102) { if (it < 6) 0xff.toByte() else mac[it % 6] }
        for (format in listOf("04:76:16:43:98:A2", "04-76-16-43-98-a2", "0476.1643.98a2")) {
            assertArrayEquals(expected, WolSender.magicPacket(format))
        }
        assertThrows(IllegalArgumentException::class.java) { WolSender.magicPacket("04:76:16:43:98:+2") }
    }

    @Test fun realSubnetAndUnicastExcludeUnrelatedInterfaces() {
        val networks = listOf(
            WolSender.Lan(ip("192.168.0.10"), ip("192.168.1.255"), 23),
            WolSender.Lan(ip("10.0.1.10"), ip("10.0.1.255"), 24)
        )
        assertEquals(
            setOf(ip("255.255.255.255"), ip("192.168.1.255"), ip("192.168.0.22")),
            WolSender.destinations("192.168.0.22", networks)
        )
        for (host in listOf("203.0.113.5", "not.an.ip.address", "192.168.0.500")) {
            assertEquals(setOf(ip("255.255.255.255")), WolSender.destinations(host, networks))
        }
    }

    @Test fun legacyBroadcastWhenInterfacesAreHidden() {
        assertEquals(
            setOf(ip("255.255.255.255"), ip("192.168.1.255")),
            WolSender.destinations("192.168.1.2", emptyList())
        )
    }

    @Test fun httpResponseStopsWakeAndExplainsAuthorization() {
        val denied = connectionNotice(RemoteHttpException(403, "Forbidden"))
        assertFalse(denied.canWake)
        assertTrue(denied.hint.contains("手机遥控"))
        assertFalse(connectionNotice(InvalidStatusResponse()).canWake)
        assertFalse(connectionNotice(RemoteHttpException(500, "Error")).canWake)
        assertTrue(connectionNotice(ConnectException()).canWake)
        assertTrue(connectionNotice(SocketTimeoutException()).canWake)
    }

    @Test fun expiredCountdownAllowsAnotherAttempt() {
        assertFalse(wakeNotice(30).canWake)
        assertTrue(wakeNotice(1).hint.contains("1 秒"))
        assertTrue(wakeNotice(0).canWake)
        assertFalse(wakeNotice(0).hint.contains("等待"))
        assertEquals(wakeNotice(0), wakeNotice(-1))
    }
}
