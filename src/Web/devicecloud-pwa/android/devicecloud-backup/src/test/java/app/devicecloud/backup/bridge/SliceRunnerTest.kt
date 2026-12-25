package app.devicecloud.backup.bridge

import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.gate.RunPermit
import app.devicecloud.engine.platform.ConditionState
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.RunLease
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.platform.ExecutionContext
import app.devicecloud.engine.platform.LeaseKind
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.RunProgress
import app.devicecloud.engine.platform.RunRequest
import app.devicecloud.engine.platform.RunRequestReason
import app.devicecloud.engine.platform.StopController
import app.devicecloud.engine.platform.StopReason
import app.devicecloud.engine.platform.fakes.FakeDeviceConditions
import app.devicecloud.engine.platform.fakes.FakeEngineClock
import app.devicecloud.engine.platform.fakes.InMemoryEngineStateStore
import app.devicecloud.engine.schedule.RunConditions
import java.io.IOException
import java.time.Duration
import kotlin.time.Duration as KotlinDuration
import kotlin.time.Duration.Companion.milliseconds
import kotlin.time.Duration.Companion.minutes
import kotlin.time.Duration.Companion.seconds
import kotlin.time.toJavaDuration
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import kotlinx.coroutines.withTimeoutOrNull
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/** The slices of `devicecloud-run` and of «copy now» (app-android.md §7.3, §7.5 and §7.6), without Android. */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [33])
class SliceRunnerTest {
    private val store = InMemoryEngineStateStore()
    private val disk = FullDisk(store)
    private val clock = FakeEngineClock()
    private val device = FakeDeviceConditions()
    private val gate = RunGate(disk, clock, "boot")
    private val control = RunControl()
    private val stop = control.open()
    private val beats = Channel<Unit>(Channel.UNLIMITED)
    private val beaten = Channel<Duration>(Channel.UNLIMITED)
    private val rechecks = Channel<Unit>(Channel.UNLIMITED)
    private val rechecked = Channel<KotlinDuration>(Channel.UNLIMITED)
    private var jobs = mapOf("wifi" to JobInfo("Photos", RunConditions(unmeteredNetwork = true)))
    private var promotes = true
    private val updates = mutableListOf<Long>()

    private var withdrawals = 0
    private var onUpdate: () -> Unit = {}

    private val host = object : SliceHost {
        override suspend fun promote(progress: RunProgress, jobName: String?) = promotes

        override fun update(progress: RunProgress, jobName: String?) {
            updates += progress.filesDone
            onUpdate()
        }

        override fun withdraw() {
            withdrawals++
        }
    }

    private var holds = 0
    private var timeouts = 0

    private fun runner(slice: RunSlice, stopBudget: KotlinDuration = 5.seconds) = SliceRunner(
        gate,
        slice,
        device,
        clock,
        { jobs[it] },
        { beaten.send(it); beats.receive() },
        { rechecked.send(it); rechecks.receive() },
        stopBudget,
        { holds++ },
        { timeouts++ },
    )

    private fun progress(jobId: String = "wifi", files: Long = 0) =
        RunProgress(jobId, RunPhase.Uploading, files, null, 0, null)

    private suspend fun permit(userJobId: String? = null): RunPermit =
        checkNotNull(gate.tryAcquire(if (userJobId == null) LeaseKind.Worker else LeaseKind.UserInitiated, userJobId))

    private suspend fun leaseIsFree(): Boolean = gate.tryAcquire(LeaseKind.Worker)?.also { gate.release(it) } != null

    private fun pendingUserRuns() = runBlocking { store.transaction { pendingUserRuns() }.map { it.jobId } }

    private fun run(limit: KotlinDuration? = 8.minutes, slice: RunSlice): SliceEnd = runBlocking {
        withTimeout(10.seconds) { runner(slice).run(permit(), host, stop, limit) }
    }

    private fun continuation(conditions: RunConditions = RunConditions.NONE, delay: Duration = Duration.ZERO) =
        RunRequest(null, RunRequestReason.Continuation, conditions.unmeteredNetwork, conditions.charging, delay)

    private suspend fun ExecutionContext.stopped(): StopReason? = stopSignal.requested().first { it != null }

    /** A state that stops taking writes, as with a full disk. */
    private class FullDisk(private val real: EngineStateStore) : EngineStateStore {
        @Volatile
        var full = false

        override suspend fun <T> transaction(block: StateTransaction.() -> T): T = real.transaction {
            val reads = this
            object : StateTransaction by reads {
                override fun putConfig(key: String, value: String?) = write { reads.putConfig(key, value) }
                override fun putRunLease(lease: RunLease?) = write { reads.putRunLease(lease) }
            }.block()
        }

        private fun write(block: () -> Unit) = if (full) throw IOException("database or disk is full") else block()
    }

    @Test
    fun aHeartbeatThatCannotBeWrittenAsksTheSliceToStop() {
        var reason: StopReason? = null

        run { _, context ->
            disk.full = true
            beats.send(Unit)
            reason = withTimeoutOrNull(3.seconds) { context.stopped() }
            disk.full = false
            SliceOutcome.Continue
        }

        assertEquals(StopReason.SystemStopped, reason)
    }

    @Test
    fun forgettingATimeoutThatNeverWasWritesNothing() = runBlocking {
        disk.full = true

        val outcome = runCatching { disk.forgetForegroundTimeout() }

        assertEquals(null, outcome.exceptionOrNull())
    }

    @Test
    fun aSliceOfTheWorkHasEightMinutesAndFreesTheLease() {
        clock.advance(Duration.ofMinutes(3))
        var deadline: Duration? = null

        val end = run { _, context -> deadline = context.deadline?.atElapsedRealtime; SliceOutcome.Done }

        assertEquals(Triple(SliceEnd(), Duration.ofMinutes(11), true), Triple(end, deadline, runBlocking { leaseIsFree() }))
    }

    @Test
    fun aRunWithoutTimeLimitHasNoDeadline() {
        var deadline: Any? = "unset"

        run(limit = null) { _, context -> deadline = context.deadline; SliceOutcome.Done }

        assertEquals(null, deadline)
    }

    @Test
    fun aPromotedSliceHasNoDeadlineAndShowsItsProgress() {
        var deadline: Any? = "unset"
        var promoted = false

        run { _, context ->
            promoted = context.promoteToForeground(progress())
            context.reportProgress(progress(files = 7))
            deadline = context.deadline
            SliceOutcome.Done
        }

        assertEquals(Triple(true, null, listOf(7L)), Triple(promoted, deadline, updates))
    }

    @Test
    fun aDeniedPromotionKeepsTheSliceShort() {
        promotes = false
        var deadline: Any? = null
        var promoted = true

        run { _, context ->
            promoted = context.promoteToForeground(progress())
            context.reportProgress(progress(files = 7))
            deadline = context.deadline?.atElapsedRealtime
            SliceOutcome.Done
        }

        assertEquals(Triple(false, Duration.ofMinutes(8), emptyList<Long>()), Triple(promoted, deadline, updates))
    }

    @Test
    fun pendingWorkIsContinuedWithTheConditionsOfTheJobInProgress() {
        val end = run { _, context -> context.reportProgress(progress()); SliceOutcome.Continue }

        assertEquals(SliceEnd(continuation(jobs.getValue("wifi").conditions)) to true, end to runBlocking { leaseIsFree() })
    }

    @Test
    fun aRunWithoutTimeLimitGoesOnInPlace() {
        var slices = 0

        val end = run(limit = null) { _, _ -> if (++slices < 3) SliceOutcome.Continue else SliceOutcome.Done }

        assertEquals(3 to SliceEnd(), slices to end)
    }

    @Test
    fun aRetryAfterDelaysTheNextSlice() {
        val end = run { _, _ -> SliceOutcome.Wait(20.minutes) }

        assertEquals(SliceEnd(continuation(delay = Duration.ofMinutes(20))), end)
    }

    @Test
    fun aNetworkFailureIsRetriedWithBackoff() {
        val end = run { _, _ -> SliceOutcome.Wait(null) }

        assertEquals(SliceEnd(retry = true), end)
    }

    @Test
    fun aRunWithoutTimeLimitLeavesItsRetryToTheWork() {
        val end = run(limit = null) { _, _ -> SliceOutcome.Wait(null) }

        assertEquals(SliceEnd(continuation(delay = Duration.ofSeconds(30))), end)
    }

    @Test
    fun aJobPausedByItsConditionsIsContinuedWhenTheyHoldAgain() {
        val end = run { _, context -> context.reportProgress(progress()); SliceOutcome.ConditionsNotMet(jobs.getValue("wifi").conditions) }

        assertEquals(SliceEnd(continuation(jobs.getValue("wifi").conditions, Duration.ofSeconds(60))), end)
    }

    @Test
    fun theConditionsAreRecheckedEverySixtySeconds() {
        var reason: StopReason? = null
        var interval: KotlinDuration? = null

        val end = runBlocking {
            withTimeout(10.seconds) {
                runner({ _, context ->
                    context.reportProgress(progress())
                    interval = rechecked.receive()
                    rechecks.send(Unit)
                    rechecked.receive()
                    assertEquals("stopped with the conditions met", null, context.stopSignal.requested().value)
                    device.network = ConditionState.NotMet
                    rechecks.send(Unit)
                    reason = context.stopped()
                    SliceOutcome.Done
                }).run(permit(), host, stop, 8.minutes)
            }
        }

        assertEquals(60.seconds to StopReason.SystemStopped, interval to reason)
        assertEquals(SliceEnd(continuation(jobs.getValue("wifi").conditions, Duration.ofSeconds(60))), end)
    }

    @Test
    fun aJobWhoseConditionsDoNotHoldIsStoppedAsSoonAsItAppears() {
        device.network = ConditionState.NotMet
        var reason: StopReason? = null

        run { _, context ->
            context.reportProgress(progress())
            reason = context.stopSignal.requested().value
            SliceOutcome.Done
        }

        assertEquals(StopReason.SystemStopped, reason)
    }

    @Test
    fun theLeaseIsRenewedWhileTheSliceRuns() {
        var interval: Duration? = null
        var taken: RunPermit? = null

        runBlocking {
            withTimeout(10.seconds) {
                runner({ _, _ ->
                    repeat(4) {
                        interval = beaten.receive()
                        clock.advance(Duration.ofSeconds(30))
                        beats.send(Unit)
                    }
                    beaten.receive()
                    taken = gate.tryAcquire(LeaseKind.Worker)
                    SliceOutcome.Done
                }).run(permit(), host, stop, 8.minutes)
            }
        }

        assertEquals(RunGate.HEARTBEAT_INTERVAL to null, interval to taken)
    }

    @Test
    fun aSliceThatLosesItsLeaseIsStopped() {
        var reason: StopReason? = null

        runBlocking {
            withTimeout(10.seconds) {
                runner({ _, context ->
                    beaten.receive()
                    // Asleep for longer than the lease lasts, and somebody else took it.
                    clock.advance(RunGate.EXPIRY.plusSeconds(1))
                    checkNotNull(RunGate(store, clock, "boot").tryAcquire(LeaseKind.Worker))
                    beats.send(Unit)
                    reason = withTimeoutOrNull(2.seconds) { context.stopped() }
                    SliceOutcome.Continue
                }).run(permit(), host, stop, 8.minutes)
            }
        }

        assertEquals(StopReason.SystemStopped, reason)
    }

    @Test
    fun aRequestPendingForTheGateRunsAfterTheSlice() {
        val requests = mutableListOf<String?>()
        val end = run { permit, _ ->
            requests += permit.request?.jobId
            if (requests.size == 1) gate.tryAcquire(LeaseKind.UserInitiated, "other")
            SliceOutcome.Done
        }

        assertEquals(listOf(null, "other") to emptyList<String>(), requests to pendingUserRuns())
        assertEquals(SliceEnd() to true, end to runBlocking { leaseIsFree() })
    }

    @Test
    fun anOrderNotedDuringASliceThatWaitsRunsAtOnce() {
        val requests = mutableListOf<String?>()

        val end = run { permit, _ ->
            requests += permit.request?.jobId
            if (requests.size > 1) return@run SliceOutcome.Done
            gate.tryAcquire(LeaseKind.UserInitiated, "other")
            SliceOutcome.ConditionsNotMet(jobs.getValue("wifi").conditions)
        }

        assertEquals(listOf(null, "other") to SliceEnd(), requests to end)
        assertEquals(emptyList<String>() to true, pendingUserRuns() to runBlocking { leaseIsFree() })
    }

    @Test
    fun anOrderNotedDuringAPausedSliceIsContinuedAtOnceAndWithoutConditions() {
        device.network = ConditionState.NotMet

        val end = run { _, context ->
            context.reportProgress(progress())
            gate.tryAcquire(LeaseKind.UserInitiated, "other")
            SliceOutcome.Continue
        }

        assertEquals(SliceEnd(continuation()), end)
        assertEquals(listOf("other") to true, pendingUserRuns() to runBlocking { leaseIsFree() })
    }

    @Test
    fun theContinuationOfAnOrderDoesNotWaitForTheConditionsOfAJob() {
        val end = runBlocking {
            withTimeout(10.seconds) {
                runner({ _, context -> context.reportProgress(progress()); SliceOutcome.Continue })
                    .run(permit("other"), host, stop, 8.minutes)
            }
        }

        assertEquals(SliceEnd(continuation()), end)
    }

    @Test
    fun aStopOfTheUserEndsTheRunAndForgetsItsRequest() {
        var reason: StopReason? = null

        val end = runBlocking {
            withTimeout(10.seconds) {
                runner({ _, context ->
                    control.stop(StopReason.UserStopped)
                    reason = context.stopSignal.requested().value
                    SliceOutcome.ConditionsNotMet(RunConditions.NONE)
                }).run(permit("wifi"), host, stop, null)
            }
        }

        assertEquals(StopReason.UserStopped to SliceEnd(), reason to end)
        assertEquals("the open runs are not held", 1, holds)
        assertEquals(emptyList<String>() to true, pendingUserRuns() to runBlocking { leaseIsFree() })
    }

    @Test
    fun aSystemStopKeepsTheRequestForTheNextSlice() {
        runBlocking {
            withTimeout(10.seconds) {
                runner({ _, _ ->
                    control.stop(StopReason.ForegroundTimeout)
                    SliceOutcome.Continue
                }).run(permit("wifi"), host, stop, null)
            }
        }

        assertEquals(listOf("wifi") to true, pendingUserRuns() to runBlocking { leaseIsFree() })
    }

    @Test
    fun aSliceThatThrowsFreesTheLeaseAndForgetsItsRequest() {
        val failure = runBlocking {
            runCatching { runner({ _, _ -> throw IOException("boom") }).run(permit("wifi"), host, stop, null) }
                .exceptionOrNull()
        }

        assertEquals("boom", failure?.message)
        assertEquals(emptyList<String>() to true, pendingUserRuns() to runBlocking { leaseIsFree() })
    }

    @Test
    fun aCancelledSliceReachesItsSafePointBeforeTheLeaseIsFreed() = runBlocking {
        val started = Channel<Unit>(1)
        var seen: Pair<StopReason?, Boolean>? = null
        val runner = runner({ _, context ->
            started.send(Unit)
            val reason = context.stopped()
            seen = reason to leaseIsFree()
            SliceOutcome.ConditionsNotMet(RunConditions.NONE)
        })
        var end: SliceEnd? = null

        withTimeout(10.seconds) {
            val running = launch(Dispatchers.Default) {
                end = runner.run(permit(), host, stop, 8.minutes, cancelReason = { StopReason.ForegroundTimeout })
            }
            assertNotNull("the slice never started", withTimeoutOrNull(2.seconds) { started.receive() })
            running.cancelAndJoin()
        }

        assertEquals(StopReason.ForegroundTimeout to false, seen)
        assertEquals(null to true, end to leaseIsFree())
        assertEquals(1, timeouts)
    }

    @Test
    fun aStoppedRunPublishesNoNotificationAgain() {
        run { _, context ->
            context.promoteToForeground(progress())
            context.reportProgress(progress(files = 1))
            stop.stop(StopReason.ForegroundTimeout)
            context.reportProgress(progress(files = 2))
            SliceOutcome.Done
        }

        assertEquals(listOf(1L) to 0, updates to withdrawals)
    }

    @Test
    fun aStoppedRunIsNotPromoted() {
        var promoted = true

        run { _, context ->
            stop.stop(StopReason.SystemStopped)
            promoted = context.promoteToForeground(progress())
            SliceOutcome.Done
        }

        assertEquals(false, promoted)
    }

    @Test
    fun aNotificationPublishedWhileTheStopArrivesIsWithdrawn() {
        onUpdate = { stop.stop(StopReason.ForegroundTimeout) }

        run { _, context ->
            context.promoteToForeground(progress())
            context.reportProgress(progress())
            SliceOutcome.Done
        }

        assertEquals(1, withdrawals)
    }

    @Test
    fun aSliceThatIgnoresTheStopIsCancelledAfterTheBudget() = runBlocking {
        val started = Channel<Unit>(1)
        val runner = runner({ _, _ -> started.send(Unit); awaitCancellation() }, stopBudget = 10.milliseconds)

        withTimeout(10.seconds) {
            val running = launch(Dispatchers.Default) { runner.run(permit(), host, stop, 8.minutes) }
            assertNotNull("the slice never started", withTimeoutOrNull(2.seconds) { started.receive() })
            running.cancelAndJoin()
        }

        assertEquals(StopReason.SystemStopped to true, stop.requested().value to leaseIsFree())
    }

    @Test
    fun aSliceThatCannotBeInterruptedKeepsItsLeaseAfterTheBudget() = runBlocking {
        val started = Channel<Unit>(1)
        val cancelled = Channel<Unit>(1)
        val release = CompletableDeferred<Unit>()
        val runner = runner({ _, _ ->
            try {
                started.send(Unit)
                awaitCancellation()
            } finally {
                // Still writing, in a call that cannot be interrupted.
                cancelled.trySend(Unit)
                withContext(NonCancellable) { release.await() }
            }
        }, stopBudget = 10.milliseconds)

        withTimeout(10.seconds) {
            val running = launch(Dispatchers.Default) { runner.run(permit(), host, stop, 8.minutes) }
            assertNotNull("the slice never started", withTimeoutOrNull(2.seconds) { started.receive() })
            assertNotNull("no heartbeat", withTimeoutOrNull(2.seconds) { beaten.receive() })
            running.cancel()
            cancelled.receive()
            clock.advance(RunGate.HEARTBEAT_INTERVAL)
            beats.send(Unit)
            val renewed = withTimeoutOrNull(2.seconds) { beaten.receive() }
            release.complete(Unit)
            running.join()

            assertNotNull("the lease is no longer renewed", renewed)
        }
        assertEquals(true, leaseIsFree())
    }

    @Test
    fun theFiguresAreThoseOfTheModule() = assertEquals(
        listOf(Duration.ofMinutes(8), Duration.ofSeconds(5), Duration.ofSeconds(60)),
        listOf(SliceLimits.SliceMaxDuration, SliceLimits.OnTimeoutStopBudget, SliceLimits.ConditionRecheckInterval)
            .map { it.toJavaDuration() },
    )
}
