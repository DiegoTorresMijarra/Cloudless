package app.devicecloud.engine.protocol.v1

import java.time.Instant
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class ProtocolDatesTest {
    @Test
    fun dates_are_written_in_utc_with_milliseconds_even_when_they_are_zero() {
        assertEquals("2026-11-20T11:00:00.000Z", ProtocolDates.format(Instant.ofEpochSecond(1_795_172_400)))
        assertEquals("2026-11-20T11:00:00.123Z", ProtocolDates.format(Instant.ofEpochSecond(1_795_172_400, 123_999_999)))
    }

    @Test
    fun dates_with_an_offset_or_without_milliseconds_are_the_same_instant() {
        val instant = Instant.ofEpochSecond(1_795_172_400)

        assertEquals(instant, ProtocolDates.parse("2026-11-20T11:00:00Z"))
        assertEquals(instant, ProtocolDates.parse("2026-11-20T12:00:00.000+01:00"))
    }

    @Test
    fun a_text_that_is_not_a_date_is_a_protocol_error() {
        val error = runCatching { ProtocolDates.parse("yesterday") }.exceptionOrNull()

        assertTrue("$error", error is ProtocolException)
    }
}
