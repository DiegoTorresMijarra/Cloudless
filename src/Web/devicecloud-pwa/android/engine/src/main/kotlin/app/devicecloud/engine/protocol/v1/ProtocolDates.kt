package app.devicecloud.engine.protocol.v1

import java.time.Instant

/** RFC 3339 in UTC with milliseconds and `Z`. */
object ProtocolDates {
    fun parse(text: String): Instant = Instant.EPOCH

    fun format(instant: Instant): String = ""
}
