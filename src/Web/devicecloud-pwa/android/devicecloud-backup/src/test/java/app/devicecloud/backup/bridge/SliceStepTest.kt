package app.devicecloud.backup.bridge

import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.RunKind
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.protocol.v1.ProtocolException
import app.devicecloud.engine.protocol.v1.RunReport
import app.devicecloud.engine.protocol.v1.RunState
import app.devicecloud.engine.protocol.v1.RunStats
import app.devicecloud.engine.run.RunOutcome
import app.devicecloud.engine.run.RunStuck
import app.devicecloud.engine.session.NotLinked
import app.devicecloud.engine.session.RelinkRequired
import java.io.IOException
import java.time.Instant
import kotlin.time.Duration.Companion.hours
import kotlin.time.Duration.Companion.minutes
import org.junit.Assert.assertEquals
import org.junit.Test

/** One test per row of the table of what each end of a run means for the slice. */
class SliceStepTest {
    private val run = LocalRun(
        "local", "job", 1, "server", "scheduled", RunKind.Normal, RunPhase.Done, "scan", Instant.EPOCH, null, null, null,
    )
    private val report = RunReport(
        "server", RunState.COMPLETED,
        RunStats(0, 0, 0, 0, 0, 0, 0, 0, 0, emptyMap(), emptyMap(), 0, 0, 0), emptyList(),
    )

    private fun step(outcome: RunOutcome, outOfTime: Boolean = false, stopped: Boolean = false) =
        stepOf(outcome, outOfTime, stopped)

    private fun halt(outcome: SliceOutcome) = JobStep.Halt(outcome)

    @Test
    fun completedGoesOnToTheNextJob() = assertEquals(JobStep.Ended, step(RunOutcome.Completed(run, report)))

    @Test
    fun endedByTheServerGoesOnToTheNextJob() = assertEquals(JobStep.Ended, step(RunOutcome.Ended(run)))

    @Test
    fun failedGoesOnToTheNextJob() = assertEquals(JobStep.Ended, step(RunOutcome.Failed(run, Exception("x"))))

    @Test
    fun rejectedGoesOnToTheNextJob() = assertEquals(JobStep.Ended, step(RunOutcome.Rejected("job_disabled")))

    @Test
    fun pausedByConditionsLeavesTheJobWaiting() = assertEquals(JobStep.Unmet, step(RunOutcome.Paused))

    @Test
    fun anOutdatedJobIsAskedForAgain() = assertEquals(JobStep.Retry, step(RunOutcome.JobOutdated))

    @Test
    fun stoppedOutOfTimeContinues() =
        assertEquals(halt(SliceOutcome.Continue), step(RunOutcome.Stopped, outOfTime = true, stopped = true))

    @Test
    fun stoppedFromOutsideContinues() =
        assertEquals(halt(SliceOutcome.Continue), step(RunOutcome.Stopped, stopped = true))

    @Test
    fun aCutRequestOutOfTimeContinues() = assertEquals(
        halt(SliceOutcome.Continue),
        step(RunOutcome.Interrupted(IOException("Canceled")), outOfTime = true, stopped = true),
    )

    @Test
    fun aLostLeaseEndsTheSlice() = assertEquals(halt(SliceOutcome.Done), step(RunOutcome.Stopped))

    @Test
    fun deferredWaitsWhatTheServerSaid() = assertEquals(
        halt(SliceOutcome.Wait(5.minutes)),
        step(RunOutcome.Deferred(5.minutes)),
    )

    @Test
    fun deferredWithoutATimeStillWaits() = assertEquals(
        halt(SliceOutcome.Wait(1.hours)),
        step(RunOutcome.Deferred(null)),
    )

    @Test
    fun aServerThatDoesNotAnswerWaitsForTheBackoff() = assertEquals(
        halt(SliceOutcome.Wait(null)),
        step(RunOutcome.Interrupted(IOException("down"))),
    )

    @Test
    fun aCredentialThatHasToBeLinkedAgainEndsTheSlice() {
        assertEquals(halt(SliceOutcome.Done), step(RunOutcome.Interrupted(RelinkRequired())))
        assertEquals(halt(SliceOutcome.Done), step(RunOutcome.Interrupted(NotLinked())))
    }

    @Test
    fun aProtocolTooOldEndsTheSlice() = assertEquals(
        halt(SliceOutcome.Done),
        step(RunOutcome.Interrupted(ProtocolException(426, "protocol_unsupported"))),
    )

    @Test
    fun aRunThatIsStuckHoldsOnlyItsJob() =
        assertEquals(JobStep.Failing, step(RunOutcome.Interrupted(RunStuck("Some uploads are left."))))

    @Test
    fun anErrorTheServerAnswersToOneRunHoldsOnlyItsJob() {
        listOf(409, 500, 503).forEach {
            assertEquals("$it", JobStep.Failing, step(RunOutcome.Interrupted(ProtocolException(it, null))))
        }
    }

    @Test
    fun whatIsOfTheWholeDeviceHaltsTheSlice() {
        listOf(401, 429, null).forEach {
            assertEquals("$it", halt(SliceOutcome.Wait(null)), step(RunOutcome.Interrupted(ProtocolException(it, null))))
        }
    }
}
