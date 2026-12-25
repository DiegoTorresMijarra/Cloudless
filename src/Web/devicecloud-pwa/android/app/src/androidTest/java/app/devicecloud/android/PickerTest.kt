package app.devicecloud.android

import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.ParcelFileDescriptor
import android.os.SystemClock
import android.provider.DocumentsContract
import androidx.test.core.app.ActivityScenario
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.By
import androidx.test.uiautomator.UiDevice
import androidx.webkit.WebViewFeature
import app.devicecloud.backup.bridge.WebViewNotice
import app.devicecloud.testing.Screen
import org.json.JSONObject
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assume.assumeTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith

/** The folder picker of the system, reached from the page through the real bridge (app-android.md §4.2). */
@RunWith(AndroidJUnit4::class)
class PickerTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val device = UiDevice.getInstance(instrumentation)
    private lateinit var scenario: ActivityScenario<MainActivity>
    private lateinit var shell: Shell

    @Before
    fun start() {
        assumeTrue("This WebView cannot run the app", WebViewNotice.current() == null)
        assumeTrue("No bridge", WebViewFeature.isFeatureSupported(WebViewFeature.WEB_MESSAGE_LISTENER))
        run("mkdir -p $FOLDER/other/inner")
        releasePermissions()
        scenario = ActivityScenario.launch(Intent(instrumentation.targetContext, MainActivity::class.java))
        shell = Shell(scenario)
        shell.waitForApp()
    }

    @After
    fun stop() {
        if (!::scenario.isInitialized) return
        scenario.close()
        releasePermissions()
    }

    @Test
    fun aCancelledPickerEndsTheCallAndKeepsNoPermission() {
        pickFolder()

        // Back goes up the folders before it closes the picker, and must not reach the app.
        val answer = answer { if ("documentsui" in device.currentPackageName.orEmpty()) device.pressBack() }

        assertEquals("cancelled_by_user" to emptyList<Uri>(), answer to held())
    }

    @Test
    fun choosesAFolderAndGivesItsPermissionAgain() {
        pickFolder(regrantFor = tree)
        val regranted = JSONObject(answer { allow() })

        assertEquals(tree.toString() to "dc-pick", regranted.getString("clientPath") to regranted.getString("displayName"))
        assertEquals(listOf(tree), held())

        // The picker opens where the last choice was made.
        releasePermissions()
        pickFolder()
        val chosen = JSONObject(answer { allow() })

        assertEquals(listOf(Uri.parse(chosen.getString("clientPath"))), held())
    }

    @Test
    fun anotherFolderThanTheOneToGiveAgainIsRefused() {
        pickFolder(regrantFor = tree)
        var inside = false

        val answer = answer {
            inside = inside || device.hasObject(By.text("inner"))
            if (inside) allow() else device.findObject(By.text("other"))?.click()
        }

        assertEquals("regrant_mismatch" to emptyList<Uri>(), answer to held())
    }

    private fun pickFolder(regrantFor: Uri? = null) {
        val options = JSONObject().apply { regrantFor?.let { put("regrantFor", it.toString()) } }
        shell.evaluate(
            "window.__pick = null; Capacitor.Plugins.DeviceCloudBackup.pickFolder($options)" +
                ".then(r => window.__pick = JSON.stringify(r), e => window.__pick = e.code); 0",
        )
    }

    /** "Use this folder" and then "Allow": both are the positive button of their screen. */
    private fun allow() {
        device.findObject(By.res("android:id/button1").enabled(true))?.click()
    }

    /** Acts on the picker until the call of the page ends. */
    private fun answer(act: () -> Unit): String {
        val deadline = SystemClock.elapsedRealtime() + PICKER_TIMEOUT_MILLIS
        while (true) {
            (shell.evaluate("window.__pick") as? String)?.let { return it }
            check(SystemClock.elapsedRealtime() < deadline) { "The picker did not end. ${Screen.describe("picker")}" }
            runCatching(act) // The picker may redraw between finding and tapping.
            device.waitForIdle()
            SystemClock.sleep(STEP_MILLIS)
        }
    }

    private fun held(): List<Uri> =
        instrumentation.targetContext.contentResolver.persistedUriPermissions.map { it.uri }

    private fun releasePermissions() = held().forEach {
        instrumentation.targetContext.contentResolver
            .releasePersistableUriPermission(it, Intent.FLAG_GRANT_READ_URI_PERMISSION)
    }

    private fun run(command: String) {
        ParcelFileDescriptor.AutoCloseInputStream(instrumentation.uiAutomation.executeShellCommand(command))
            .use { it.readBytes() }
    }

    /** Android 10 gives the folders under "Documents" `home:` ids, and the later ones `primary:`. */
    private val tree: Uri = DocumentsContract.buildTreeDocumentUri(
        "com.android.externalstorage.documents",
        if (Build.VERSION.SDK_INT == Build.VERSION_CODES.Q) "home:dc-pick" else "primary:Documents/dc-pick",
    )

    private companion object {
        const val FOLDER = "/sdcard/Documents/dc-pick"
        const val PICKER_TIMEOUT_MILLIS = 60_000L
        const val STEP_MILLIS = 500L
    }
}
