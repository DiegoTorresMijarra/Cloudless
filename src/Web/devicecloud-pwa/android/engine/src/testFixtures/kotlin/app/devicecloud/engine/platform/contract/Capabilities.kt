package app.devicecloud.engine.platform.contract

import org.junit.Assume

/**
 * Skips the test, visibly, when the adapter declared that it cannot simulate [capability]. The reason
 * is shown in the report of the skipped test and printed to the output.
 */
internal fun <C : Enum<C>> requireSimulable(unsupported: Map<C, String>, vararg capability: C) {
    for (needed in capability) {
        val reason = unsupported[needed] ?: continue
        val message = "Not simulable by this adapter: $needed. Reason: $reason"
        println(message)
        Assume.assumeTrue(message, false)
    }
}
