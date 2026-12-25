package app.devicecloud.backup.bridge

import app.devicecloud.engine.run.RunOutcome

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

internal fun stepOf(outcome: RunOutcome, outOfTime: Boolean, stopRequested: Boolean): JobStep =
    JobStep.Halt(SliceOutcome.Done)
