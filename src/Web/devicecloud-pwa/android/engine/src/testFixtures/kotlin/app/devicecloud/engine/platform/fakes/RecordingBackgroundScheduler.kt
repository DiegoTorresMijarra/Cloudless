package app.devicecloud.engine.platform.fakes

import app.devicecloud.engine.platform.BackgroundScheduler
import app.devicecloud.engine.platform.RunRequest

/** Records what was enqueued, without running anything. */
class RecordingBackgroundScheduler : BackgroundScheduler {
    val periodicTicks = mutableListOf<Int>()
    val runs = mutableListOf<RunRequest>()
    val userInitiatedRuns = mutableListOf<RunRequest>()

    override fun ensurePeriodicTick(intervalMinutes: Int) {
        periodicTicks += intervalMinutes
    }

    override fun enqueueRun(request: RunRequest) {
        runs += request
    }

    override fun enqueueUserInitiatedRun(request: RunRequest) {
        userInitiatedRuns += request
    }
}
