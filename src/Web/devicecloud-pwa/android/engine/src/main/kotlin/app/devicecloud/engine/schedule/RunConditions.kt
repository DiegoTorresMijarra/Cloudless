package app.devicecloud.engine.schedule

import app.devicecloud.engine.platform.ConditionState
import app.devicecloud.engine.platform.DeviceConditions

/** What a run asks of the Device before it copies (app-android.md §7.2). */
data class RunConditions(val unmeteredNetwork: Boolean = false, val charging: Boolean = false) {
    /** A condition that cannot be known counts as met. */
    fun metBy(device: DeviceConditions): Boolean =
        (!unmeteredNetwork || device.unmeteredNetwork() != ConditionState.NotMet) &&
            (!charging || device.externalPower() != ConditionState.NotMet)

    /** True when whatever meets these conditions also meets [other]. */
    internal fun includes(other: RunConditions): Boolean =
        (unmeteredNetwork || !other.unmeteredNetwork) && (charging || !other.charging)

    companion object {
        val NONE = RunConditions()

        /**
         * The conditions a single work waits for, for Jobs that ask for [sets]: the least demanding ones that are really
         * those of a Job, since a mix of two would let the work run when neither may copy. Of those that do not include
         * one another, one [device] meets now goes first, and waiting for Wi-Fi before waiting to be plugged in.
         */
        fun ofOneOf(sets: List<RunConditions>, device: DeviceConditions?): RunConditions {
            val all = sets.distinct()
            val least = all.filter { set -> all.none { it != set && set.includes(it) } }.sortedBy { it.charging }
            return least.firstOrNull { device != null && it.metBy(device) } ?: least.first()
        }
    }
}
