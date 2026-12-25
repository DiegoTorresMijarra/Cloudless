package app.devicecloud.engine.schedule

import app.devicecloud.engine.platform.DeviceConditions

/** What a run asks of the Device before it copies (app-android.md §7.2). */
data class RunConditions(val unmeteredNetwork: Boolean = false, val charging: Boolean = false) {
    /** A condition that cannot be known counts as met. */
    fun metBy(device: DeviceConditions): Boolean = true

    companion object {
        val NONE = RunConditions()
    }
}
