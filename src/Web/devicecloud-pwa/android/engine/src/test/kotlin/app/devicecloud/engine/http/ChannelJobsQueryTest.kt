package app.devicecloud.engine.http

import app.devicecloud.engine.protocol.HttpBackupProtocolClient
import java.io.IOException
import kotlin.time.Duration
import kotlin.time.Duration.Companion.milliseconds
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.SocketPolicy
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

/** The job query is made under the lock of the tick: it is tried once and briefly, and WorkManager repeats it. */
class ChannelJobsQueryTest {
    @get:Rule
    val harness = ChannelHarness()

    private val arrivals get() = harness.server.arrivals

    @Test
    fun the_job_query_is_tried_once_when_the_server_cannot_answer() {
        harness.server.fallback = { MockResponse().setResponseCode(503).setBody("{}") }

        val outcome = runCatching { HttpBackupProtocolClient(harness.channel).getJobs(null) }

        assertTrue("$outcome", outcome.exceptionOrNull() is IOException)
        assertEquals(1, arrivals.size)
        assertEquals(emptyList<Duration>(), harness.clock.sleeps)
    }

    @Test
    fun the_job_query_gives_up_on_a_server_that_stays_silent() {
        harness.server.fallback = { MockResponse().setSocketPolicy(SocketPolicy.NO_RESPONSE) }
        // Far longer than the limit of the query and far shorter than the read timeout of the channel.
        val watchdog = Thread {
            try {
                Thread.sleep(5_000)
                harness.channel.client.dispatcher.cancelAll()
                cancelled = true
            } catch (_: InterruptedException) {
            }
        }.also { it.start() }

        val outcome = runCatching { HttpBackupProtocolClient(harness.channel, jobsTimeout = 300.milliseconds).getJobs(null) }
        watchdog.interrupt()
        watchdog.join()

        assertTrue("$outcome", outcome.exceptionOrNull() is IOException)
        assertTrue("the query was still waiting after 5 s", !cancelled)
    }

    @Volatile
    private var cancelled = false
}
