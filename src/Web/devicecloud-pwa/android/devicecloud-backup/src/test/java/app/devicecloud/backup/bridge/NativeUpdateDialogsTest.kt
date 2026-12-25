package app.devicecloud.backup.bridge

import android.Manifest.permission.HIDE_OVERLAY_WINDOWS
import android.app.Activity
import android.app.AlertDialog
import android.content.DialogInterface
import android.provider.Settings
import android.widget.TextView
import app.devicecloud.engine.protocol.v1.ContentHash
import app.devicecloud.engine.update.UpdateOffer
import java.time.Duration
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.shadows.ShadowDialog

@RunWith(RobolectricTestRunner::class)
class NativeUpdateDialogsTest {
    private val activity = Robolectric.buildActivity(Activity::class.java).setup().get()
    private val offer = UpdateOffer("1.1.0", 10100, "a.apk", 1, ContentHash.parse("sha256:" + "a".repeat(64)))
    private val dialogs = NativeUpdateDialogs { activity }

    /** A normal permission: a device grants it at install, Robolectric does not. */
    @Before
    fun grantThePermission() = shadowOf(activity.application).grantPermissions(HIDE_OVERLAY_WINDOWS)

    private fun <T> answer(button: Int, ask: suspend () -> T): Pair<T, String?> = runBlocking {
        ShadowDialog.reset()
        val result = async(Dispatchers.Unconfined) { ask() }
        shadowOf(activity.mainLooper).idle()
        val dialog = ShadowDialog.getLatestDialog() as AlertDialog?
        val message = dialog?.findViewById<TextView>(android.R.id.message)?.text?.toString()
        shadowOf(activity.mainLooper).idleFor(Duration.ofSeconds(2))
        dialog?.getButton(button)?.performClick()
        shadowOf(activity.mainLooper).idle()
        result.await() to message
    }

    @Test
    fun installIsConfirmedWithTheVersionOnScreen() {
        val (accepted, message) = answer(DialogInterface.BUTTON_POSITIVE) { dialogs.confirmInstall(offer) }
        val (refused, _) = answer(DialogInterface.BUTTON_NEGATIVE) { dialogs.confirmInstall(offer) }

        assertEquals(listOf(true, false), listOf(accepted, refused))
        assertTrue(message.orEmpty(), "1.1.0" in message.orEmpty())
    }

    @Test
    fun withoutAScreenNothingIsConfirmed() = runBlocking {
        assertEquals(false, NativeUpdateDialogs { null }.confirmInstall(offer))
    }

    @Test
    fun theSettingsOfUnknownSourcesOpenOnlyWhenAccepted() {
        answer(DialogInterface.BUTTON_NEGATIVE) { dialogs.explainUnknownSources() }
        assertNull(shadowOf(activity).nextStartedActivity)

        answer(DialogInterface.BUTTON_POSITIVE) { dialogs.explainUnknownSources() }

        val started = shadowOf(activity).nextStartedActivity
        assertEquals(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, started?.action)
        assertEquals("package:${activity.packageName}", started?.dataString)
    }
}
