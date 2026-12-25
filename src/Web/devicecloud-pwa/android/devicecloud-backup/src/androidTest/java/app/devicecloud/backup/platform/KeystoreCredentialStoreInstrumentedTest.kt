package app.devicecloud.backup.platform

import android.app.KeyguardManager
import android.content.Context
import android.os.SystemClock
import android.system.Os
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import app.devicecloud.engine.platform.CredentialUnreadable
import app.devicecloud.engine.platform.StoredCredential
import app.devicecloud.testing.Screen
import java.io.File
import java.time.Instant
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith

/** What only a device can show: the real key, the locked phone and the file permissions. */
@RunWith(AndroidJUnit4::class)
class KeystoreCredentialStoreInstrumentedTest {
    private val context: Context = ApplicationProvider.getApplicationContext()
    private val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
    private val directory = KeystoreCredentialStore.directoryOf(context)
    private val file = File(directory, KeystoreCredentialStore.FILE_NAME)

    private val credential = StoredCredential(
        refreshToken = "rt-instrumented-secret-0123456789",
        deviceId = "8a1f0c1e-1111-4c1a-9a55-000000000001",
        serverUrls = listOf("https://nas.local:8443"),
        issuedAt = Instant.parse("2026-05-01T10:11:12.345Z"),
    )

    @Before
    fun startWithoutCredential() = forgetCredential(context)

    private fun save(value: StoredCredential = credential) = runBlocking { KeystoreCredentialStore(context).save(value) }

    private fun load() = runBlocking { KeystoreCredentialStore(context).load() }

    @Test
    fun keyCannotBeExportedAndTheFileHidesTheToken() {
        save()

        assertEquals(credential, load())
        assertNull(AndroidKeystoreKeys(context).existing()!!.encoded)
        assertFalse(String(file.readBytes(), Charsets.ISO_8859_1).contains(credential.refreshToken))
    }

    /** Stands for the file copied to another phone, which has its own key. */
    @Test
    fun fileEncryptedWithAnotherKeyIsUnreadable() {
        save()
        AndroidKeystoreKeys(context).create()

        val failure = runCatching { load() }.exceptionOrNull()

        assertTrue("$failure", failure is CredentialUnreadable)
        assertTrue(file.isFile)
    }

    @Test
    fun otherUsersCannotReadTheFile() {
        save()

        assertEquals(0, Os.stat(file.path).st_mode and 0b111)
        // Positive control: the same command reads the file as the app itself.
        assertTrue(device.executeShellCommand("run-as ${context.packageName} cat ${file.path}").isNotEmpty())
        // The shell is another user, as any other app is; its error goes to stderr.
        assertEquals("", device.executeShellCommand("cat ${file.path}"))
    }

    @Test
    fun savesAndLoadsWithTheScreenLocked() {
        val keyguard = context.getSystemService(KeyguardManager::class.java)
        save()
        device.executeShellCommand("locksettings set-pin $PIN")
        try {
            device.executeShellCommand("input keyevent KEYCODE_SLEEP")
            waitUntil("the device is locked") { keyguard.isDeviceLocked }

            assertEquals(credential, load())
            val rotated = credential.copy(refreshToken = "rt-rotated-while-locked")
            save(rotated)
            assertEquals(rotated, load())
        } finally {
            removePin(keyguard)
        }
    }

    /** Step by step and checked: a PIN left behind would break every later test on the device. */
    private fun removePin(keyguard: KeyguardManager) {
        device.executeShellCommand("locksettings clear --old $PIN")
        waitUntil("the PIN is removed") { !keyguard.isDeviceSecure }
        // Without a PIN the device counts as unlocked while the keyguard still covers every window, and a
        // dismissal asked before the screen is awake leaves its PIN pad there for the rest of the run.
        device.executeShellCommand("input keyevent KEYCODE_WAKEUP")
        waitUntil("the screen is on") { device.isScreenOn }
        waitUntil("the keyguard is gone") {
            device.executeShellCommand("wm dismiss-keyguard")
            !keyguard.isKeyguardLocked
        }
        assertFalse(keyguard.isDeviceSecure)
    }

    private fun waitUntil(what: String, condition: () -> Boolean) {
        val limit = SystemClock.elapsedRealtime() + 30_000
        while (!condition()) {
            check(SystemClock.elapsedRealtime() < limit) { "Timed out waiting until $what. ${Screen.describe("keyguard")}" }
            SystemClock.sleep(100)
        }
    }

    private companion object {
        const val PIN = "1234"
    }
}
