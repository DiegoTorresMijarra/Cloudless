package app.devicecloud.engine.schedule

import java.time.Instant
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.ZoneId
import java.time.temporal.ChronoUnit

/**
 * Five fields: minute, hour, day of month, month and day of week, with numbers, `*`, ranges, lists and steps
 * (agente-pc.md §5, as `CronSchedule` of the PC agent).
 */
class CronSchedule private constructor(
    private val minutes: List<Int>,
    private val hours: List<Int>,
    private val days: Set<Int>,
    private val months: Set<Int>,
    private val weekDays: Set<Int>,
    private val anyDay: Boolean,
    private val anyWeekDay: Boolean,
) {
    /**
     * The first firing after [after]. A local time skipped by a time change fires right after the gap; a repeated one
     * fires only the first time.
     */
    fun nextAfter(after: Instant, zone: ZoneId): Instant? {
        val rules = zone.rules
        // Looks back further than any time change, so a skipped or repeated hour is not missed.
        val start = LocalDateTime.ofInstant(after, zone).truncatedTo(ChronoUnit.MINUTES).minusHours(3)
        var date = start.toLocalDate()
        repeat(SEARCH_DAYS) {
            if (matches(date)) {
                for (hour in hours) {
                    for (minute in minutes) {
                        var local = date.atTime(hour, minute)
                        if (local < start) continue
                        while (rules.getValidOffsets(local).isEmpty()) local = local.plusMinutes(1)
                        // The first offset of a repeated time is its first occurrence.
                        val instant = local.toInstant(rules.getValidOffsets(local).first())
                        if (instant > after) return instant
                    }
                }
            }
            date = date.plusDays(1)
        }
        return null
    }

    private fun matches(date: LocalDate): Boolean {
        if (date.monthValue !in months) return false
        val day = date.dayOfMonth in days
        val weekDay = date.dayOfWeek.value % 7 in weekDays
        // As cron: with both day fields restricted, either of them is enough.
        return if (anyDay || anyWeekDay) day && weekDay else day || weekDay
    }

    companion object {
        /** Eight years: a 29 February can be that far from the previous one. */
        private const val SEARCH_DAYS = 366 * 8
        private val NUMBER = Regex("[0-9]{1,4}")

        /** Null when it is not understood or would never fire. */
        fun parse(text: String?): CronSchedule? {
            val fields = text?.split(' ', '\t')?.filter { it.isNotEmpty() } ?: return null
            if (fields.size != 5) return null
            val minutes = field(fields[0], 0, 59) ?: return null
            val hours = field(fields[1], 0, 23) ?: return null
            val days = field(fields[2], 1, 31) ?: return null
            val months = field(fields[3], 1, 12) ?: return null
            val weekDays = field(fields[4], 0, 7) ?: return null
            val schedule = CronSchedule(
                minutes.sorted(), hours.sorted(), days, months, weekDays.map { it % 7 }.toSet(),
                fields[2].startsWith('*'), fields[4].startsWith('*'),
            )
            val first = LocalDate.of(2000, 1, 1)
            return schedule.takeIf { s -> (0 until SEARCH_DAYS).any { s.matches(first.plusDays(it.toLong())) } }
        }

        private fun field(text: String, min: Int, max: Int): Set<Int>? {
            val values = mutableSetOf<Int>()
            for (item in text.split(',')) {
                val parts = item.split('/')
                if (parts.size > 2) return null
                val step = if (parts.size == 2) number(parts[1])?.takeIf { it > 0 } ?: return null else 1
                val range = parts[0]
                val (from, to) = if (range == "*") {
                    min to max
                } else {
                    val ends = range.split('-')
                    if (ends.size > 2 || (ends.size == 1 && parts.size == 2)) return null
                    val from = number(ends[0]) ?: return null
                    from to (if (ends.size == 2) number(ends[1]) ?: return null else from)
                }
                if (from < min || to > max || from > to) return null
                for (value in from..to step step) values += value
            }
            return values
        }

        private fun number(text: String): Int? = if (NUMBER.matches(text)) text.toInt() else null
    }
}
