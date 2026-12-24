package app.devicecloud.engine.http

import kotlin.time.Duration
import kotlin.time.Duration.Companion.hours
import kotlin.time.Duration.Companion.minutes
import kotlin.time.Duration.Companion.seconds
import okhttp3.mockwebserver.MockResponse
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

private const val BATCH = "api/backup/runs/r1/manifest"

class ChannelRetryTest {
    @get:Rule
    val harness = ChannelHarness()

    private val arrivals get() = harness.server.arrivals
    private val sleeps get() = harness.clock.sleeps

    @Test
    fun a_429_with_retry_after_repeats_the_same_body_not_earlier() {
        harness.server.answer(429, """{"code":"rate_limited"}""", "Retry-After" to "20")

        assertEquals(200, harness.channel.send("POST", BATCH, """{"batchId":"b1"}"""))

        assertEquals(listOf("""{"batchId":"b1"}""", """{"batchId":"b1"}"""), arrivals.map { it.body })
        assertTrue("repeated after ${arrivals[1].at}", arrivals[1].at >= 20.seconds)
    }

    @Test
    fun retry_after_may_be_a_date_and_never_means_less_than_a_second() {
        harness.server.answer(503, "{}", "Retry-After" to "Fri, 20 Nov 2026 10:00:30 GMT")
        harness.server.answer(503, "{}", "Retry-After" to "0")

        harness.channel.get("api/backup/device/jobs")

        assertEquals(listOf(30.seconds, 1.seconds), sleeps)
    }

    @Test
    fun without_retry_after_the_wait_doubles_up_to_five_minutes_and_stops_at_ten_attempts() {
        harness.server.fallback = { MockResponse().setResponseCode(503).setBody("{}") }

        val error = harness.channel.fails("GET", "api/backup/device/jobs")

        assertEquals(503, error.status)
        assertEquals(10, arrivals.size)
        assertEquals(listOf(2, 4, 8, 16, 32, 64, 128, 256, 300).map { it.seconds }, sleeps)
    }

    @Test
    fun a_retry_after_over_five_minutes_is_for_the_caller_to_schedule() {
        harness.server.answer(429, """{"code":"run_limit_exceeded"}""", "Retry-After" to "3600")

        val error = harness.channel.fails("POST", "api/backup/runs", "{}")

        assertEquals(1.hours, error.retryAfter)
        assertEquals(1, arrivals.size)
        assertEquals(emptyList<Duration>(), sleeps)
    }

    @Test
    fun the_wait_is_never_longer_than_five_minutes() {
        harness.server.answer(429, "{}", "Retry-After" to "300")

        harness.channel.get("api/backup/device/jobs")

        assertEquals(listOf(5.minutes), sleeps)
    }

    @Test
    fun network_errors_of_the_closed_list_are_retried() {
        val listed = listOf(
            "GET" to "api/backup/device/runs/r1/pending-uploads",
            "POST" to "api/backup/runs",
            "POST" to BATCH,
            "POST" to "api/backup/runs/r1/plan/close",
            "POST" to "api/backup/runs/r1/replans",
            "POST" to "api/backup/runs/r1/complete",
            "POST" to "api/backup/runs/r1/cancel",
            "POST" to "api/uploads/u1/finalize",
        )
        for ((method, route) in listed) {
            val before = arrivals.size
            harness.server.dropAfterRequest()

            assertEquals(route, 200, harness.channel.outcome(method, route))
            assertEquals(route, 2, arrivals.size - before)
        }
    }

    @Test
    fun requests_outside_the_closed_list_are_never_repeated() {
        val unlisted = listOf(
            "POST" to "api/devices/me/unlink",
            "POST" to "connect/token",
            "POST" to "uploads",
            "PATCH" to "uploads/u1",
        )
        for ((method, route) in unlisted) {
            for (failure in listOf("network", "429", "503 now")) {
                val before = arrivals.size
                when (failure) {
                    "network" -> harness.server.dropAfterRequest()
                    "429" -> harness.server.answer(429, "{}", "Retry-After" to "20")
                    // OkHttp on its own repeats a 503 that asks for no wait.
                    else -> harness.server.answer(503, "{}", "Retry-After" to "0")
                }

                harness.channel.breaks(method, route)

                assertEquals("$route, $failure", 1, arrivals.size - before)
            }
        }
        assertEquals(emptyList<Duration>(), sleeps)
    }

    @Test
    fun a_forbidden_request_throws_its_code_and_is_not_retried() {
        harness.server.answer(403, """{"code":"session_kind_not_allowed","status":403}""")

        val error = harness.channel.fails("GET", "api/backup/device/jobs")

        assertEquals("session_kind_not_allowed", error.code)
        assertEquals(403, error.status)
        assertEquals(1, arrivals.size)
    }
}
