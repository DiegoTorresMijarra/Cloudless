package app.devicecloud.engine.schedule

import java.time.Instant
import java.time.ZoneId

/** Five fields: minute, hour, day of month, month and day of week (agente-pc.md §5, as `CronSchedule` of the PC). */
class CronSchedule private constructor() {
    /** The first firing after [after]; null when there is none. */
    fun nextAfter(after: Instant, zone: ZoneId): Instant? = null

    companion object {
        /** Null when it is not understood or would never fire. */
        fun parse(text: String?): CronSchedule? = null
    }
}
