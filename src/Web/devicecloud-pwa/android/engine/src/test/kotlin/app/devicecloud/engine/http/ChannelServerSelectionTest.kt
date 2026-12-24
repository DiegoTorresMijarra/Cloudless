package app.devicecloud.engine.http

import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

private const val JOBS = "api/backup/device/jobs"

class ChannelServerSelectionTest {
    @get:Rule
    val harness = ChannelHarness()

    private val alternative by lazy { harness.newServer() }

    @Test
    fun an_unreachable_primary_gives_way_to_the_alternative_which_is_remembered() {
        val dead = harness.deadUrl()
        val channel = harness.channelTo(dead, alternative.url)

        assertEquals(200, channel.outcome("GET", JOBS))
        harness.log.clear()
        assertEquals(200, channel.outcome("GET", JOBS))

        assertEquals(2, alternative.arrivals.size)
        assertEquals("the primary is not tried again", 0, harness.log.count { dead in it })
        assertEquals("no wait to change of URL", 0, harness.clock.sleeps.size)
    }

    @Test
    fun an_http_error_of_the_primary_does_not_change_the_url() {
        val channel = harness.channelTo(harness.server.url, alternative.url)
        harness.server.answer(500)

        assertEquals(500, channel.fails("GET", JOBS).status)
        channel.get(JOBS)

        assertEquals(2, harness.server.arrivals.size)
        assertEquals(0, alternative.arrivals.size)
    }

    @Test
    fun requests_that_are_never_repeated_do_not_fall_back_but_the_next_one_does() {
        for ((method, route) in listOf(
            "POST" to "uploads", "PATCH" to "uploads/u1", "POST" to "connect/token", "POST" to "api/devices/me/unlink",
        )) {
            val channel = harness.channelTo(harness.deadUrl(), alternative.url)
            val before = alternative.arrivals.size

            channel.breaks(method, route)
            assertEquals(route, before, alternative.arrivals.size)

            assertEquals(route, 200, channel.outcome(method, route))
            assertEquals(route, before + 1, alternative.arrivals.size)
        }
    }

    @Test
    fun a_request_that_may_have_arrived_is_not_sent_again_to_the_alternative() {
        val channel = harness.channelTo(harness.server.url, alternative.url)
        harness.server.dropAfterRequest()

        channel.breaks("POST", "api/devices/me/unlink")

        assertEquals(1, harness.server.arrivals.size)
        assertEquals(0, alternative.arrivals.size)
    }

    @Test
    fun a_retried_request_goes_to_the_alternative_after_a_network_error() {
        val channel = harness.channelTo(harness.server.url, alternative.url)
        harness.server.dropAfterRequest()

        assertEquals(200, channel.outcome("GET", JOBS))

        assertEquals(1, harness.server.arrivals.size)
        assertEquals(1, alternative.arrivals.size)
    }
}
