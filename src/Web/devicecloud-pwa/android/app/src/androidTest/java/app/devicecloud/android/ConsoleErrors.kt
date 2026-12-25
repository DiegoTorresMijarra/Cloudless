package app.devicecloud.android

import android.os.ParcelFileDescriptor
import android.os.Process
import android.util.Log
import androidx.test.platform.app.InstrumentationRegistry
import java.util.UUID

/**
 * The console errors of the page since this was built, the first load included.
 *
 * A debug build of Capacitor writes them to the log (`Capacitor/Console`). Reading them there needs no client of
 * ours on the WebView, which could only be set once the page was already loading.
 */
class ConsoleErrors {
    private val marker = "console errors from here ${UUID.randomUUID()}".also { Log.i(MARKER_TAG, it) }

    /** Those that contain none of [expected]. */
    fun unexpected(expected: List<String>): List<String> {
        val command = "logcat -d -v raw --pid=${Process.myPid()} -s $CONSOLE_TAG:E $MARKER_TAG:I"
        val output = InstrumentationRegistry.getInstrumentation().uiAutomation.executeShellCommand(command)
        val lines = ParcelFileDescriptor.AutoCloseInputStream(output).bufferedReader().use { it.readLines() }
        val start = lines.indexOf(marker)
        check(start >= 0) { "The log no longer holds the start of the test" }
        return lines.drop(start + 1)
            .filter { MESSAGE in it }
            .map { it.substringAfter(MESSAGE) }
            .filter { error -> (expected + OF_CAPACITOR).none { it in error } }
    }

    private companion object {
        const val CONSOLE_TAG = "Capacitor/Console"
        const val MARKER_TAG = "ConsoleErrors"
        const val MESSAGE = " - Msg: "

        /** Capacitor's `SystemBars` injects its CSS before the document exists, on every start. */
        const val OF_CAPACITOR = "Error injecting safe area CSS: "
    }
}
