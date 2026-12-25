package app.devicecloud.engine.http

import app.devicecloud.engine.protocol.HttpBackupProtocolClient
import app.devicecloud.engine.protocol.JobsResult
import java.io.IOException
import kotlin.time.Duration
import kotlin.time.Duration.Companion.milliseconds
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.SocketPolicy
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

/** The server may have closed a connection kept for reuse: the job query is then sent once more. */
class ChannelReusedConnectionTest {
    @get:Rule
    val harness = ChannelHarness()

    private val server get() = harness.server
    private val client by lazy { HttpBackupProtocolClient(harness.channel) }

    private fun answerJobs() = server.answer(304, "", "ETag" to "\"a\"")

    /** A first query, which leaves its connection in the pool. */
    private fun connect() {
        answerJobs()
        client.getJobs("\"a\"")
    }

    @Test
    fun a_query_on_a_reused_connection_that_was_closed_is_sent_again() {
        connect()
        server.dropAfterRequest()
        answerJobs()

        val outcome = runCatching { client.getJobs("\"a\"") }

        assertTrue("$outcome", outcome.getOrNull() is JobsResult.NotModified)
        assertEquals(3, server.arrivals.size)
        assertEquals(emptyList<Duration>(), harness.clock.sleeps)
    }

    @Test
    fun it_is_sent_again_only_once() {
        connect()
        server.dropAfterRequest()
        server.dropAfterRequest()
        answerJobs()

        val outcome = runCatching { client.getJobs("\"a\"") }

        assertTrue("$outcome", outcome.exceptionOrNull() is IOException)
        assertEquals(3, server.arrivals.size)
    }

    @Test
    fun it_is_sent_again_to_the_same_server() {
        val alternative = harness.newServer()
        val client = HttpBackupProtocolClient(harness.channelTo(server.url, alternative.url))
        answerJobs()
        client.getJobs("\"a\"")
        server.dropAfterRequest()
        answerJobs()

        val outcome = runCatching { client.getJobs("\"a\"") }

        assertTrue("$outcome", outcome.isSuccess)
        assertEquals(3, server.arrivals.size)
        assertEquals(0, alternative.arrivals.size)
    }

    @Test
    fun a_query_on_a_new_connection_is_tried_once() {
        server.dropAfterRequest()
        answerJobs()

        val outcome = runCatching { client.getJobs("\"a\"") }

        assertTrue("$outcome", outcome.exceptionOrNull() is IOException)
        assertEquals(1, server.arrivals.size)
    }

    @Test
    fun a_busy_server_is_not_asked_again() {
        for (status in listOf(429, 503)) {
            connect()
            val before = server.arrivals.size
            server.answer(status)

            val outcome = runCatching { client.getJobs("\"a\"") }

            assertTrue("$status: $outcome", outcome.exceptionOrNull() is IOException)
            assertEquals("$status", before + 1, server.arrivals.size)
        }
    }

    @Test
    fun a_query_that_times_out_is_not_sent_again() {
        val brief = HttpBackupProtocolClient(harness.channel, jobsTimeout = 500.milliseconds)
        answerJobs()
        brief.getJobs("\"a\"")
        server.fallback = { MockResponse().setSocketPolicy(SocketPolicy.NO_RESPONSE) }

        val outcome = runCatching { brief.getJobs("\"a\"") }

        assertTrue("$outcome", outcome.exceptionOrNull() is IOException)
        assertEquals(2, server.arrivals.size)
    }

    @Test
    fun a_patch_on_a_reused_connection_that_was_closed_is_not_repeated() {
        connect()
        server.dropAfterRequest()
        server.answer(200)

        harness.channel.breaks("PATCH", "api/uploads/1")

        assertEquals(2, server.arrivals.size)
    }
}
