package app.devicecloud.backup.platform

import android.os.SystemClock
import java.time.Duration
import java.time.Instant
import java.util.UUID
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf

@RunWith(RobolectricTestRunner::class)
class AndroidAppEnvironmentTest {
    @Test
    @Suppress("DEPRECATION")
    fun versionComesFromTheInstalledPackage() {
        val info = shadowOf(app().packageManager).getInternalMutablePackageInfo(app().packageName)
        info.versionName = "1.2.3"
        info.longVersionCode = 45

        val environment = AndroidAppEnvironment(app())

        assertEquals("1.2.3" to 45L, environment.appVersion to environment.versionCode)
    }

    @Test
    fun thePrimaryAbiIsMappedToTheProtocolName() {
        val abis = listOf("arm64-v8a", "x86_64", "armeabi-v7a", "armeabi", "x86", "riscv64")

        assertEquals(
            listOf("arm64", "x64", "arm", "arm", "x86", "riscv64"),
            abis.map { AndroidAppEnvironment(app(), abis = listOf(it, "x86")).abi },
        )
    }

    @Test
    fun reportsTheApiAndTheFoldersOutsideBackups() {
        val environment = AndroidAppEnvironment(app())

        assertEquals(36 to app().noBackupFilesDir.path, environment.sdkInt to environment.paths.noBackupDir)
    }

    @Test
    fun theBootIdIsOneRandomValuePerProcess() {
        val first = AndroidAppEnvironment(app()).processBootId

        assertEquals(first, AndroidAppEnvironment(app()).processBootId)
        assertTrue("not a UUID: '$first'", runCatching { UUID.fromString(first) }.isSuccess)
    }

    @Test
    fun legacyStorageOnlyExistsOnApi29() {
        fun legacy(sdk: Int, system: Boolean) =
            AndroidAppEnvironment(app(), sdkInt = sdk, isExternalStorageLegacy = { system }).legacyExternalStorage

        assertEquals(listOf(true, false, false), listOf(legacy(29, true), legacy(29, false), legacy(30, true)))
    }

    @Test
    fun theClockIsMonotonicSinceBootAndReadsTheWallTime() {
        SystemClock.setCurrentTimeMillis(SystemClock.uptimeMillis())
        org.robolectric.shadows.ShadowSystemClock.advanceBy(Duration.ofMinutes(5))
        val clock = AndroidEngineClock()

        assertEquals(Duration.ofMillis(SystemClock.elapsedRealtime()), clock.elapsedRealtime())
        assertTrue(Duration.between(clock.wallNow(), Instant.now()).abs() < Duration.ofMinutes(1))
    }
}
