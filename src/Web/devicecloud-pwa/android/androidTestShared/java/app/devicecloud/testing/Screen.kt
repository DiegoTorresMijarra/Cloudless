package app.devicecloud.testing

import android.app.KeyguardManager
import android.os.SystemClock
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File

/** What was on the screen when a test gave up: nobody watches the emulator of the CI. */
object Screen {
    /**
     * Keeps the window hierarchy and a screenshot with the results of the run, and says where the device
     * stood. For the message of the failure: it must be taken before the test closes its own screens.
     */
    fun describe(tag: String): String {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val device = UiDevice.getInstance(instrumentation)
        // The Android Gradle plugin brings this directory back to build/outputs.
        val directory = InstrumentationRegistry.getArguments().getString("additionalTestOutputDir")
            ?.let(::File) ?: File(instrumentation.targetContext.cacheDir, "screens")
        val name = "$tag-${SystemClock.uptimeMillis()}"
        directory.mkdirs()
        runCatching { device.dumpWindowHierarchy(File(directory, "$name.xml")) }
        runCatching { device.takeScreenshot(File(directory, "$name.png")) }
        val keyguard = instrumentation.targetContext.getSystemService(KeyguardManager::class.java)
        val screenOn = runCatching { device.isScreenOn }.getOrNull()
        return "screen on: $screenOn, keyguard shown: ${keyguard.isKeyguardLocked}, " +
            "package on top: ${device.currentPackageName}; see $name.xml and .png"
    }
}
