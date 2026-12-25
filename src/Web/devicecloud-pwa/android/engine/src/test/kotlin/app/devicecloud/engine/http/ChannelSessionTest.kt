package app.devicecloud.engine.http

import java.io.IOException
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Rule
import org.junit.Test

class ChannelSessionTest {
    @get:Rule
    val harness = ChannelHarness()

    private val arrivals get() = harness.server.arrivals
    private fun authorizations() = arrivals.map { it.request.getHeader("Authorization") }

    @Test
    fun a_401_gets_one_new_token_and_one_resend() {
        harness.server.answer(401)

        assertEquals(200, harness.channel.send("POST", "api/backup/runs", "{}"))

        assertEquals(listOf("Bearer access-1", "Bearer access-2"), authorizations())
        assertEquals(listOf("access-1"), harness.session.refreshed)
    }

    @Test
    fun a_second_401_is_an_error_without_another_refresh() {
        harness.server.answer(401)
        harness.server.answer(401)

        assertEquals(401, harness.channel.fails("GET", "api/backup/device/jobs").status)
        assertEquals(2, arrivals.size)
        assertEquals(1, harness.session.refreshed.size)
    }

    @Test
    fun without_a_new_token_the_401_reaches_the_caller() {
        harness.session.renewable = false
        harness.server.answer(401)

        assertEquals(401, harness.channel.fails("GET", "api/backup/device/jobs").status)
        assertEquals(1, arrivals.size)
    }

    @Test
    fun a_tus_write_is_not_resent_after_a_401() {
        harness.server.answer(401)

        assertEquals(401, harness.channel.fails("PATCH", "uploads/u1", "data").status)

        assertEquals(1, arrivals.size)
        assertEquals("the next request has a new token", listOf("access-1"), harness.session.refreshed)
    }

    @Test
    fun a_session_that_cannot_give_a_token_is_not_asked_again() {
        // It may have sent a connect/token that the server received.
        val failure = IOException("token request timed out")
        harness.session.broken = failure

        assertSame(failure, harness.channel.outcome("GET", "api/backup/device/jobs"))

        assertEquals(1, harness.session.reads)
        assertEquals(0, arrivals.size)
    }

    @Test
    fun a_426_closes_the_channel_except_the_catalog() {
        assertNull(harness.channel.protocolUnsupported)
        harness.server.answer(426, """{"code":"protocol_unsupported","minimum":2,"current":3}""")

        assertEquals("protocol_unsupported", harness.channel.fails("GET", "api/backup/device/jobs").code)

        assertEquals("protocol_unsupported", harness.channel.protocolUnsupported?.code)
        for (route in listOf("api/backup/runs", "uploads/u1", "api/devices/me/unlink")) {
            assertEquals(route, "protocol_unsupported", harness.channel.fails("GET", route).code)
        }
        assertEquals("protocol_unsupported", harness.channel.fails("POST", "api/backup/device/jobs").code)
        assertEquals(1, arrivals.size)
        assertEquals(200, harness.channel.get("api/agent-releases"))
        assertEquals(200, harness.channel.get("api/agent-releases/packages/app.apk"))
        assertEquals(3, arrivals.size)
    }

    @Test
    fun after_a_426_the_query_of_jobs_still_goes_out_and_another_426_keeps_the_rest_closed() {
        harness.server.answer(426, """{"code":"protocol_unsupported"}""")
        harness.channel.fails("GET", "api/backup/device/jobs")
        harness.server.answer(426, """{"code":"protocol_unsupported"}""")

        harness.channel.fails("GET", "api/backup/device/jobs")

        assertEquals("The query reached the server again", 2, arrivals.size)
        harness.channel.fails("GET", "uploads/u1")
        assertEquals(2, arrivals.size)
        assertEquals("protocol_unsupported", harness.channel.protocolUnsupported?.code)
    }

    @Test
    fun the_token_the_query_needs_is_asked_on_a_closed_channel_and_says_nothing_of_the_protocol() {
        harness.server.answer(426, """{"code":"protocol_unsupported"}""")
        harness.channel.fails("GET", "api/backup/device/jobs")

        assertEquals(200, harness.channel.outcome("POST", "connect/token"))

        assertEquals("protocol_unsupported", harness.channel.protocolUnsupported?.code)
    }

    @Test
    fun an_accepted_query_of_jobs_opens_the_channel_again() {
        for (status in listOf(200, 304)) {
            harness.server.answer(426, """{"code":"protocol_unsupported"}""")
            harness.channel.fails("GET", "api/backup/device/jobs")
            harness.server.answer(status, "")

            assertEquals(status, harness.channel.outcome("GET", "api/backup/device/jobs"))

            assertNull("After a $status", harness.channel.protocolUnsupported)
            assertEquals(200, harness.channel.get("uploads/u1"))
        }
    }
}
