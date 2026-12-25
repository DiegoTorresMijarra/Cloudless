package app.devicecloud.engine.run

import app.devicecloud.engine.protocol.v1.RunState
import app.devicecloud.engine.protocol.v1.RunDto
import app.devicecloud.engine.http.ChannelHarness
import app.devicecloud.engine.platform.ConditionState
import app.devicecloud.engine.platform.StopReason
import app.devicecloud.engine.protocol.BackupProtocolClient
import app.devicecloud.engine.protocol.HttpBackupProtocolClient
import app.devicecloud.engine.protocol.v1.OpenRunRequest
import app.devicecloud.engine.protocol.v1.ProtocolException
import app.devicecloud.engine.protocol.v1.ReplanRequest
import app.devicecloud.engine.protocol.v1.CompleteRunRequest
import app.devicecloud.engine.tus.UploadOutcome
import kotlin.time.Duration.Companion.minutes
import kotlinx.coroutines.awaitCancellation
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.SocketPolicy
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Rule
import org.junit.Test

/** A stop is obeyed in less than five seconds, whatever the slice is waiting for (§7.5). */
class RunStopTest {
    @get:Rule
    val harness = ChannelHarness()

    private val u = UploadWorld()
    private val http by lazy { HttpBackupProtocolClient(harness.channel) }

    @Test
    fun `a stop during the wait of a rate limit ends the slice`() {
        u.world.write("photo")
        u.intercept = { _, _ -> u.scan.write("photo", "edited!"); null }
        u.server.replanAnswer = { throw ProtocolException(429, "rate_limited", retryAfter = 4.minutes) }
        // A wait that only ends when the slice gives it up.
        u.pause = {
            u.scan.stop.stop(StopReason.UserStopped)
            awaitCancellation()
        }

        val outcome = runCatching { u.run() }

        assertEquals("the slice was still waiting 20 s after the stop: $outcome", RunOutcome.Stopped, outcome.getOrNull())
    }

    @Test
    fun `a stop cancels the opening of the run`() = stopsWhileUnanswered { fake ->
        object : BackupProtocolClient by fake {
            override fun openRun(request: OpenRunRequest) = http.openRun(request)
        }
    }

    @Test
    fun `a stop cancels the listing of pending uploads`() = stopsWhileUnanswered { fake ->
        // Only a run the device did not plan lists them.
        u.server.run = RunDto("run-9", "job-1", RunState.UPLOADING, null, 1, u.scan.clock.wallNow(), 0, 0)
        object : BackupProtocolClient by fake {
            override fun listPendingUploads(runId: String) = http.listPendingUploads(runId)
        }
    }

    @Test
    fun `a stop cancels a replan`() {
        u.intercept = { _, _ -> u.scan.write("photo", "edited!"); null }
        stopsWhileUnanswered { fake ->
            object : BackupProtocolClient by fake {
                override fun replan(runId: String, request: ReplanRequest) = http.replan(runId, request)
            }
        }
    }

    @Test
    fun `a stop cancels the question about the state of the run`() {
        u.intercept = { _, _ -> UploadOutcome.Denied(ProtocolException(507, "quota_exceeded")) }
        stopsWhileUnanswered { fake ->
            object : BackupProtocolClient by fake {
                override fun getRun(runId: String) = http.getRun(runId)
            }
        }
    }

    @Test
    fun `a stop cancels the completion`() = stopsWhileUnanswered { fake ->
        object : BackupProtocolClient by fake {
            override fun complete(runId: String, request: CompleteRunRequest) = http.complete(runId, request)
        }
    }

    @Test
    fun `conditions that stop holding during a replan pause the slice at once`() {
        u.world.job = u.world.job.copy(schedule = u.world.job.schedule.copy(wifiOnly = true))
        u.world.write("photo")
        u.intercept = { _, _ -> u.scan.write("photo", "edited!"); null }
        u.protocol = object : BackupProtocolClient by u.server.client {
            override fun replan(runId: String, request: ReplanRequest) = http.replan(runId, request)
        }
        harness.server.fallback = {
            u.conditions.network = ConditionState.NotMet
            u.recheck.trySend(Unit)
            MockResponse().setSocketPolicy(SocketPolicy.NO_RESPONSE)
        }

        assertEquals(RunOutcome.Paused, u.run())
    }

    /** The stop is raised when the request reaches a server that never answers it. */
    private fun stopsWhileUnanswered(protocol: (BackupProtocolClient) -> BackupProtocolClient) {
        u.world.write("photo")
        u.protocol = protocol(u.server.client)
        var gaveUp = false
        val watchdog = Thread {
            try {
                Thread.sleep(5_000)
                gaveUp = true
                harness.channel.client.dispatcher.cancelAll()
            } catch (_: InterruptedException) {
            }
        }
        harness.server.fallback = {
            u.scan.stop.stop(StopReason.UserStopped)
            watchdog.start()
            MockResponse().setSocketPolicy(SocketPolicy.NO_RESPONSE)
        }

        val outcome = u.run()
        watchdog.interrupt()
        watchdog.join()

        assertFalse("the call was still waiting 5 s after the stop", gaveUp)
        assertEquals(RunOutcome.Stopped, outcome)
    }
}
