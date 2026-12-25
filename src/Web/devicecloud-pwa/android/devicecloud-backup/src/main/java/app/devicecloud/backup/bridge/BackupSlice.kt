package app.devicecloud.backup.bridge

import app.devicecloud.engine.protocol.v1.ProtocolException
import app.devicecloud.engine.run.RunOutcome
import app.devicecloud.engine.session.NotLinked
import app.devicecloud.engine.session.RelinkRequired
import java.io.IOException
import kotlin.time.Duration.Companion.hours

/** What the slice does after the run of one Job. */
internal sealed interface JobStep {
    /** The Job is over for now, however it went: on to the next one. */
    data object Ended : JobStep

    /** Its conditions do not hold: it waits, the others go on. */
    data object Unmet : JobStep

    /** The copy of the Job is out of date: the Jobs are asked for before trying again. */
    data object Retry : JobStep

    /** Nothing else is copied in this slice. */
    data class Halt(val outcome: SliceOutcome) : JobStep
}

/** [outOfTime] and [stopRequested] tell why the engine stopped: by the deadline of the slice or from outside. */
internal fun stepOf(outcome: RunOutcome, outOfTime: Boolean, stopRequested: Boolean): JobStep = when (outcome) {
    is RunOutcome.Completed, is RunOutcome.Ended, is RunOutcome.Failed, is RunOutcome.Rejected -> JobStep.Ended
    RunOutcome.Paused -> JobStep.Unmet
    RunOutcome.JobOutdated -> JobStep.Retry
    RunOutcome.Stopped -> JobStep.Halt(if (outOfTime || stopRequested) SliceOutcome.Continue else SliceOutcome.Done)
    is RunOutcome.Deferred -> JobStep.Halt(SliceOutcome.Wait(outcome.retryAfter ?: DEFAULT_DEFER))
    is RunOutcome.Interrupted ->
        JobStep.Halt(if (outOfTime || stopRequested) SliceOutcome.Continue else interrupted(outcome.cause))
}

/** What follows a failure to talk to the server: nothing when only the user can mend it. */
internal fun interrupted(cause: IOException): SliceOutcome {
    val hopeless = cause is RelinkRequired || cause is NotLinked ||
        (cause is ProtocolException && cause.status == UPGRADE_REQUIRED)
    return if (hopeless) SliceOutcome.Done else SliceOutcome.Wait(null)
}

private val DEFAULT_DEFER = 1.hours
private const val UPGRADE_REQUIRED = 426
