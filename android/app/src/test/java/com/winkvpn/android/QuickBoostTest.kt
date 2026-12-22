package com.winkvpn.android

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Test
import java.net.ConnectException

class QuickBoostTest {
    private fun node(tag: String, udp: Boolean, region: String = "jp") =
        RemoteNode(tag, "socks", udp, "", region, emptyList())

    private val initial = RemoteStatus(
        running = false, selectedTag = "dl", mode = "console_only",
        nodes = listOf(node("dl", false), node("A", true), node("B", true)),
        upBps = 0, downBps = 0, pcIp = "", suggestedNsIp = "", nat = null, quickConfig = "{}"
    )

    private inner class Target : QuickTarget {
        val calls = mutableListOf<String>()
        var read: () -> RemoteStatus = { initial }
        var best: suspend () -> String = { "B" }
        override suspend fun status(): RemoteStatus { calls += "status"; return read() }
        override suspend fun wake() { calls += "wake" }
        override suspend fun recommend(scene: String, tags: List<String>): String {
            calls += "$scene ${tags.joinToString()}"
            return best()
        }
        override suspend fun start(snapshot: RemoteStatus, tag: String): RemoteStatus {
            calls += "start $tag"
            return snapshot.copy(running = true, selectedTag = tag)
        }
    }

    @Test fun wakeOnceThenChooseUdp() = runBlocking {
        val target = Target()
        var attempts = 0
        target.read = { if (attempts++ < 2) throw ConnectException() else initial }
        val result = quickBoost(target, retryMillis = 1) { _, _ -> }
        assertTrue(result.running)
        assertEquals(listOf("status", "wake", "status", "status", "game A, B", "start B"), target.calls)
    }

    @Test fun onlineDownloadPreservesModeAndIncludesHttpNodes() = runBlocking {
        val target = Target()
        target.read = { initial.copy(mode = "download_proxy") }
        quickBoost(target) { _, _ -> }
        assertEquals(listOf("status", "download dl, A, B", "start B"), target.calls)
    }

    @Test fun boundedResendAndRecheckAfterWake() = runBlocking {
        val target = Target()
        var probes = 0
        var attempts = 0
        target.read = { if (attempts++ < 3) throw ConnectException() else initial }
        target.best = { if (probes++ == 0) "" else "A" }
        quickBoost(target, retryMillis = 1, resendAfterMillis = 0, networkGraceMillis = 1) { _, _ -> }
        assertEquals(2, target.calls.count { it == "wake" })
        assertEquals(2, probes)
        assertEquals("start A", target.calls.last())
    }

    @Test fun noChangesToActiveSessionOrUnapprovedDesktop() = runBlocking {
        val target = Target()
        target.read = { initial.copy(running = true) }
        quickBoost(target) { _, _ -> }
        target.read = { throw RemoteHttpException(403, "Forbidden") }
        val error = runCatching { quickBoost(target) { _, _ -> } }.exceptionOrNull()
        assertTrue(error is RemoteHttpException)
        assertEquals(listOf("status", "status"), target.calls)
    }

    @Test fun rejectedOrUnknownResultsDoNotStart() = runBlocking {
        for (tag in listOf("", "unknown", "dl")) {
            val target = Target()
            target.best = { tag }
            assertTrue(runCatching { quickBoost(target) { _, _ -> } }.isFailure)
            assertFalse(target.calls.any { it.startsWith("start") })
        }
    }

    @Test fun cancellationDuringProbesAndWakeTimeoutDoNotStart() = runBlocking {
        val target = Target()
        val measuring = CompletableDeferred<Unit>()
        target.best = { measuring.complete(Unit); awaitCancellation() }
        val job = launch { quickBoost(target) { _, _ -> } }
        measuring.await()
        job.cancelAndJoin()
        target.read = { throw ConnectException() }
        assertTrue(runCatching { quickBoost(target, waitMillis = 5, retryMillis = 100) { _, _ -> } }.isFailure)
        assertEquals(listOf("status", "game A, B", "status", "wake"), target.calls)
    }

    @Test fun candidateLimitPrioritizesSelectionFavoritesAndDifferentRegions() {
        val nodes = (1..10).map { node("n$it", true) } + node("hk", true, "hk")
        val st = initial.copy(nodes = nodes, selectedTag = "n8", favorites = setOf("n9"))
        assertEquals(listOf("n8", "n9", "hk", "n1", "n2", "n3"), st.candidates())
        assertEquals(listOf("n8", "n7", "n9", "hk", "n1", "n2"), st.copy(learnedTag = "n7").candidates())
    }
}
