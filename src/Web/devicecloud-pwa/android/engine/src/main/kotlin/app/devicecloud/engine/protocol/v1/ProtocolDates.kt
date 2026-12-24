package app.devicecloud.engine.protocol.v1

import java.time.Instant
import java.time.OffsetDateTime
import java.time.ZoneOffset
import java.time.format.DateTimeFormatter
import java.time.format.DateTimeParseException

/** RFC 3339 in UTC with milliseconds and `Z`. */
object ProtocolDates {
    private val format = DateTimeFormatter.ofPattern("yyyy-MM-dd'T'HH:mm:ss.SSS'Z'").withZone(ZoneOffset.UTC)

    // OffsetDateTime and not Instant.parse, which on Android only takes `Z`.
    fun parse(text: String): Instant =
        try {
            OffsetDateTime.parse(text).toInstant()
        } catch (e: DateTimeParseException) {
            throw ProtocolException(null, null, detail = "Not a date: $text")
        }

    fun format(instant: Instant): String = format.format(instant)
}
