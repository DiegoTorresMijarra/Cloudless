package app.devicecloud.engine.schedule

import java.time.Instant
import java.time.ZoneId
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Test

/** The tables of the PC agent (tests/Unit/Agent/SchedulingTests.cs). */
class CronScheduleTest {
    private val madrid = ZoneId.of("Europe/Madrid")

    private fun next(cron: String, after: String): String? =
        CronSchedule.parse(cron)?.nextAfter(Instant.parse(after), madrid)?.toString()

    @Test
    fun keepsTheLocalHourAcrossTheSpringChange() {
        assertEquals("2026-03-29T01:00:00Z", next("0 3 * * *", "2026-03-28T02:00:00Z"))
        assertEquals("2026-03-30T01:00:00Z", next("0 3 * * *", "2026-03-29T01:00:00Z"))
    }

    @Test
    fun keepsTheLocalHourAcrossTheAutumnChange() {
        assertEquals("2026-10-25T02:00:00Z", next("0 3 * * *", "2026-10-24T01:00:00Z"))
        assertEquals("2026-10-26T02:00:00Z", next("0 3 * * *", "2026-10-25T02:00:00Z"))
    }

    @Test
    fun runsAnHourThatDoesNotExistRightAfterTheGap() {
        assertEquals("2026-03-29T01:00:00Z", next("30 2 * * *", "2026-03-28T12:00:00Z"))
        assertEquals("2026-03-30T00:30:00Z", next("30 2 * * *", "2026-03-29T01:00:00Z"))
    }

    @Test
    fun runsARepeatedHourOnlyOnce() {
        assertEquals("2026-10-25T00:30:00Z", next("30 2 * * *", "2026-10-24T12:00:00Z"))
        assertEquals("2026-10-26T01:30:00Z", next("30 2 * * *", "2026-10-25T00:30:00Z"))
        // Asked from inside the repeated hour, the second occurrence does not count.
        assertEquals("2026-10-26T01:30:00Z", next("30 2 * * *", "2026-10-25T01:15:00Z"))
    }

    @Test
    fun matchesEitherDayFieldWhenBothAreRestricted() {
        // The 1st of the month or a Friday: 2 January 2026 is a Friday.
        assertEquals("2026-01-01T23:00:00Z", next("0 0 1 * 5", "2026-01-01T00:00:00Z"))
        // 7 is Sunday: 4 January 2026.
        assertEquals("2026-01-04T02:00:00Z", next("0 3 * * 7", "2026-01-02T12:00:00Z"))
    }

    @Test
    fun acceptsTheSupportedForms() {
        listOf(
            "*/15 * * * *", "0,30 * * * *", "0 3 * * *", "0 3 * * 1", "0 3 * * 7", "0 8-18/2 * * 1-5", "0 3 20 * *",
            "0,30 9-10 * * *", "0 0 1 * 5", "0 */6 * * *",
        ).forEach { assertNotNull(it, CronSchedule.parse(it)) }
    }

    @Test
    fun rejectsWhatItDoesNotUnderstandOrNeverFires() {
        listOf(
            "0 0 L * *", "0 0 15W * *", "0 0 * * 1#2", "0 0 * * 5L", "0 0 0 * * *", "0 0 * *", "", "   ", "60 * * * *",
            "* 24 * * *", "0 0 0 * *", "0 0 32 * *", "0 0 * 13 *", "0 0 * 0 *", "0 0 * * 8", "5-1 * * * *", "*/0 * * * *",
            "a * * * *", "0 0 * JAN *", "0 0 * * MON", "0 0 31 2 *", "0,,5 * * * *", "0 0 * * -1",
        ).forEach { assertNull(it, CronSchedule.parse(it)) }
        assertNull(CronSchedule.parse(null))
    }
}
