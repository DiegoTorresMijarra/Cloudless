package app.devicecloud.engine.http

import kotlin.time.Duration
import kotlin.time.Duration.Companion.seconds
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

private const val JOBS = "api/backup/device/jobs"

class ChannelBudgetTest {
    @get:Rule
    val harness = ChannelHarness()

    private val sleeps get() = harness.clock.sleeps

    private fun limits(requests: Int, tus: Int): String =
        """{"current":1,"minimum":1,"supported":[1],"limits":{"batchMaxEntries":5000,"batchMaxBytes":4194304,
           "planMaxEntries":2000000,"pathMaxChars":4096,"pathMaxSegments":64,"maxFileBytes":53687091200,
           "maxPatchBytes":67108864,"maxConcurrentUploads":4,"requestsPerMinute":$requests,"tusRequestsPerMinute":$tus,
           "runInactivityMinutes":60,"maxRunDays":7,"restoreRequestsPerMinute":300,"maxConcurrentRestoreDownloads":2}}"""

    private fun publish(requests: Int, tus: Int) {
        harness.server.answer(200, limits(requests, tus))
        harness.channel.get("api/backup/protocol")
    }

    private fun times(count: Int, route: String) = repeat(count) { harness.channel.get(route) }

    @Test
    fun until_the_limits_are_read_the_published_ones_of_the_protocol_apply_at_80_percent() {
        times(48, JOBS)
        assertEquals(emptyList<Duration>(), sleeps)

        times(1, JOBS)
        assertEquals(listOf(60.seconds), sleeps)
    }

    @Test
    fun each_family_has_80_percent_of_its_limit_in_any_minute() {
        publish(10, 20)

        times(7, JOBS) // The read of the limits was the first of eight.
        times(16, "uploads/u1")
        assertEquals(emptyList<Duration>(), sleeps)

        times(1, JOBS)
        assertEquals(listOf(60.seconds), sleeps)
        times(16, "api/uploads/u1")
        times(1, "uploads/u1")
        assertEquals(listOf(60.seconds, 60.seconds), sleeps)
    }

    @Test
    fun reading_the_limits_again_recalculates_the_budget() {
        publish(10, 20)
        publish(100, 200)

        times(78, JOBS)
        assertEquals(emptyList<Duration>(), sleeps)

        times(1, JOBS)
        assertEquals(listOf(60.seconds), sleeps)
    }

    @Test
    fun the_limits_answer_still_reaches_its_reader() {
        harness.server.answer(200, limits(10, 20))

        val body = harness.channel.client
            .newCall(okhttp3.Request.Builder().url(harness.channel.url("api/backup/protocol")).build())
            .execute().use { it.body.string() }

        assertEquals(limits(10, 20), body)
    }
}
