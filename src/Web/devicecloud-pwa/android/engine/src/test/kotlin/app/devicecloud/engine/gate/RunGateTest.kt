package app.devicecloud.engine.gate

import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.LeaseKind
import app.devicecloud.engine.platform.PendingUserRun
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.platform.fakes.FakeEngineClock
import app.devicecloud.engine.platform.fakes.InMemoryEngineStateStore
import java.time.Duration
import java.time.Instant
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.coroutines.yield
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class RunGateTest {
    private val store = InMemoryEngineStateStore()
    private val clock = FakeEngineClock()

    private fun gate(bootId: String = "boot-1") = RunGate(store, clock, bootId)

    private fun seconds(n: Long) = clock.advance(Duration.ofSeconds(n))

    private fun pending() = runBlocking { store.transaction { pendingUserRuns().map { it.jobId } } }

    private fun lease() = runBlocking { store.transaction { runLease() } }

    @Test
    fun aFreeGateIsTakenWithTheBootAndBothClocks() = runBlocking<Unit> {
        seconds(5)

        val permit = gate().tryAcquire(LeaseKind.Worker)

        assertNotNull(permit)
        val row = lease()!!
        assertEquals(permit!!.ownerId, row.ownerId)
        assertEquals("boot-1", row.ownerBootId)
        assertEquals(LeaseKind.Worker, row.kind)
        assertEquals(clock.wallNow(), row.heartbeatAt)
        assertEquals(Duration.ofSeconds(5), row.heartbeatElapsed)
    }

    @Test
    fun aSecondRunOfTheSameBootIsRejectedAndItsCopyNowIsNoted() = runBlocking<Unit> {
        gate().tryAcquire(LeaseKind.Worker)
        seconds(10)

        assertNull(gate().tryAcquire(LeaseKind.UserInitiated, "photos"))

        assertEquals(listOf("photos"), pending())
    }

    @Test
    fun anOrderOfAJobStartedAgainKeepsItsTimeAndDoesNotReplaceANewerOne() = runBlocking<Unit> {
        val gate = gate()
        val first = clock.wallNow()
        seconds(10)

        val permit = gate.tryAcquire(LeaseKind.UserInitiated, "photos", orderedAt = first)!!
        assertEquals(first, permit.request?.requestedAt)
        gate.release(permit)

        seconds(10)
        gate.release(gate.tryAcquire(LeaseKind.UserInitiated, "photos")!!)
        val newer = clock.wallNow()

        assertEquals(newer, gate.tryAcquire(LeaseKind.UserInitiated, "photos", orderedAt = first)?.request?.requestedAt)
    }

    @Test
    fun aRejectedScheduledRunNotesNothing() = runBlocking<Unit> {
        assertNotNull(gate().tryAcquire(LeaseKind.Worker))

        assertNull(gate().tryAcquire(LeaseKind.Worker))

        assertEquals(emptyList<String>(), pending())
    }

    @Test
    fun aShutGateWaitsForItsHolderAndGivesItselfToNobody() = runBlocking<Unit> {
        val gate = gate()
        val permit = gate.tryAcquire(LeaseKind.Worker)!!
        val signalled = CompletableDeferred<Unit>()
        var ran = false

        val shutting = async(Dispatchers.Default) {
            gate.whileShut(Duration.ofSeconds(10), { signalled.complete(Unit) }) { ran = true }
        }
        assertNotNull("The holder was not told to stop", withTimeoutOrNull(5_000) { signalled.await() })
        assertFalse("Ran with the gate held", ran)
        assertNull(gate.tryAcquire(LeaseKind.UserInitiated, "photos"))
        assertEquals(emptyList<String>(), pending())

        gate.release(permit)

        assertTrue(shutting.await())
        assertTrue(ran)
        assertNotNull(gate.tryAcquire(LeaseKind.Worker))
    }

    @Test
    fun aHolderThatDoesNotLeaveKeepsTheBlockFromRunning() = runBlocking<Unit> {
        val gate = gate()
        val permit = gate.tryAcquire(LeaseKind.Worker)!!
        var ran = false

        assertFalse(gate.whileShut(Duration.ofMillis(200), {}) { ran = true })

        assertFalse(ran)
        gate.release(permit)
        assertNotNull(gate.tryAcquire(LeaseKind.Worker))
    }

    @Test
    fun aLeaseOfAnotherBootIsFreeAtOnce() = runBlocking<Unit> {
        gate("dead").tryAcquire(LeaseKind.Worker)
        seconds(10)

        val permit = gate("new").tryAcquire(LeaseKind.Worker)

        assertNotNull(permit)
        assertEquals("new", lease()?.ownerBootId)
    }

    @Test
    fun withoutRenewalTheLeaseExpiresAt90Seconds() = runBlocking<Unit> {
        gate().tryAcquire(LeaseKind.Worker)
        seconds(89)
        assertNull(gate().tryAcquire(LeaseKind.Worker))

        seconds(1)

        assertNotNull(gate().tryAcquire(LeaseKind.Worker))
    }

    @Test
    fun aRenewedLeaseDoesNotExpire() = runBlocking<Unit> {
        val gate = gate()
        val permit = gate.tryAcquire(LeaseKind.Worker)!!
        repeat(5) {
            seconds(30)
            assertTrue(gate.renew(permit))
        }
        seconds(89)

        assertNull(gate().tryAcquire(LeaseKind.Worker))
    }

    @Test
    fun theWallClockDoesNotExpireNorExtendALease() = runBlocking<Unit> {
        gate().tryAcquire(LeaseKind.Worker)
        clock.setWall(Instant.parse("2040-01-01T00:00:00Z"))
        assertNull(gate().tryAcquire(LeaseKind.Worker))

        clock.setWall(Instant.parse("2000-01-01T00:00:00Z"))
        seconds(90)

        assertNotNull(gate().tryAcquire(LeaseKind.Worker))
    }

    @Test
    fun anOwnerThatLostTheLeaseCannotRenewNorReleaseTheNewOne() = runBlocking<Unit> {
        val gate = gate()
        val old = gate.tryAcquire(LeaseKind.Worker)!!
        seconds(90)
        val new = gate.tryAcquire(LeaseKind.UserInitiated)!!
        gate.tryAcquire(LeaseKind.UserInitiated, "photos")

        assertEquals(false, gate.renew(old))
        gate.release(old)
        assertNull(gate.releaseOrNext(old))

        assertEquals(new.ownerId, lease()?.ownerId)
        assertTrue(gate.renew(new))
    }

    @Test
    fun aCopyNowNotedWhileTheOwnerFinishesKeepsTheLeaseUntilItRuns() = runBlocking<Unit> {
        val gate = gate()
        val permit = gate.tryAcquire(LeaseKind.Worker)!!
        gate.tryAcquire(LeaseKind.UserInitiated, "photos")
        seconds(60)

        val next = gate.releaseOrNext(permit)

        assertEquals("photos", next?.jobId)
        assertEquals(permit.ownerId, lease()?.ownerId)
        // Kept as renewed, and the request stays until it is done: a death now does not lose it.
        assertEquals(clock.elapsedRealtime(), lease()?.heartbeatElapsed)
        assertEquals(listOf("photos"), pending())

        gate.userRunDone(permit, next!!)
        assertNull(gate.releaseOrNext(permit))
        assertNull(lease())
    }

    @Test
    fun aRequestRepeatedWhileItsJobRunsIsRunAgain() = runBlocking<Unit> {
        val gate = gate()
        val permit = gate.tryAcquire(LeaseKind.Worker)!!
        gate.tryAcquire(LeaseKind.UserInitiated, "photos")
        val first = gate.releaseOrNext(permit)!!
        seconds(1)
        gate.tryAcquire(LeaseKind.UserInitiated, "photos")

        gate.userRunDone(permit, first)

        assertEquals(PendingUserRun("photos", clock.wallNow()), gate.releaseOrNext(permit))
    }

    @Test
    fun theCopyNowOfTheRunThatTakesTheGateStaysUntilItIsDone() = runBlocking<Unit> {
        gate("dead").tryAcquire(LeaseKind.Worker)
        gate("dead").tryAcquire(LeaseKind.UserInitiated, "photos")

        val gate = gate("new")
        val permit = gate.tryAcquire(LeaseKind.UserInitiated, "photos")!!

        // A process that dies now leaves the request to the next owner.
        assertEquals(listOf("photos"), pending())

        gate.userRunDone(permit, permit.request!!)
        assertEquals(emptyList<String>(), pending())
        assertNull(gate.releaseOrNext(permit))
    }

    @Test
    fun aCopyNowThatTakesAFreeGateIsNotedUntilItIsDone() = runBlocking<Unit> {
        gate().tryAcquire(LeaseKind.UserInitiated, "photos")

        assertEquals(listOf("photos"), pending())
    }

    @Test
    fun whoeverLostTheLeaseCannotWrite() = runBlocking<Unit> {
        val gate = gate()
        val old = gate.tryAcquire(LeaseKind.Worker)!!
        seconds(90)
        val new = gate.tryAcquire(LeaseKind.UserInitiated)!!

        val failure = runCatching { gate.transaction(old) { putConfig("written", "old") } }.exceptionOrNull()

        assertTrue("$failure", failure is LeaseLost)
        assertNull(store.transaction { config("written") })
        gate.transaction(new) { putConfig("written", "new") }
        assertEquals("new", store.transaction { config("written") })
    }

    @Test
    fun aStaleOwnerDoesNotForgetARequest() = runBlocking<Unit> {
        val gate = gate()
        val old = gate.tryAcquire(LeaseKind.Worker)!!
        seconds(90)
        gate.tryAcquire(LeaseKind.Worker)
        gate.tryAcquire(LeaseKind.UserInitiated, "photos")

        gate.userRunDone(old, store.transaction { pendingUserRuns() }.single())

        assertEquals(listOf("photos"), pending())
    }

    /** Suspends and honours cancellation before and after the commit, as the real store does. */
    private inner class SuspendingStore(var afterCommit: () -> Unit = {}) : EngineStateStore {
        override suspend fun <T> transaction(block: StateTransaction.() -> T): T {
            yield()
            val result = store.transaction(block)
            afterCommit()
            yield()
            return result
        }
    }

    @Test
    fun aRunCancelledWhileItTakesTheGateDoesNotKeepIt() = runBlocking<Unit> {
        val suspending = SuspendingStore()
        var got = false
        val run = launch(start = CoroutineStart.LAZY) {
            RunGate(suspending, clock, "boot-1").tryAcquire(LeaseKind.UserInitiated, "photos")
            got = true
        }
        suspending.afterCommit = { run.cancel() }

        run.join()

        assertFalse(got)
        assertNull(lease())
        assertEquals(listOf("photos"), pending())
    }

    @Test
    fun aCancelledRunStillFreesTheGate() = runBlocking<Unit> {
        val gate = RunGate(SuspendingStore(), clock, "boot-1")
        val held = CompletableDeferred<Unit>()
        val run = launch {
            val permit = gate.tryAcquire(LeaseKind.Worker)!!
            try {
                held.complete(Unit)
                awaitCancellation()
            } finally {
                gate.release(permit)
            }
        }
        held.await()

        run.cancelAndJoin()

        assertNull(lease())
    }

    @Test
    fun releaseFreesTheGateAndKeepsTheRequests() = runBlocking<Unit> {
        val gate = gate()
        val permit = gate.tryAcquire(LeaseKind.Worker)!!
        gate.tryAcquire(LeaseKind.UserInitiated, "photos")

        gate.release(permit)

        assertNull(lease())
        assertEquals(listOf("photos"), pending())
    }

    @Test
    fun manyCompetingRunsGetOnlyOnePermit() = runBlocking<Unit> {
        val permits = (1..50).map { async(Dispatchers.Default) { gate().tryAcquire(LeaseKind.Worker) } }.awaitAll()

        assertEquals(1, permits.count { it != null })
    }

    @Test
    fun keepAliveRenewsEvery30SecondsUntilTheLeaseIsLost() = runBlocking<Unit> {
        val gate = gate()
        val permit = gate.tryAcquire(LeaseKind.Worker)!!
        val waits = mutableListOf<Duration>()

        gate.keepAlive(permit) { wait ->
            waits += wait
            clock.advance(wait)
            if (waits.size == 4) {
                assertEquals(clock.elapsedRealtime() - wait, lease()?.heartbeatElapsed)
                gate.release(permit)
            }
        }

        assertEquals(List(4) { Duration.ofSeconds(30) }, waits)
    }
}
