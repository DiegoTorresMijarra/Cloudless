package app.devicecloud.backup.bridge

import android.Manifest.permission.HIDE_OVERLAY_WINDOWS
import android.app.Activity
import android.app.AlertDialog
import android.content.DialogInterface
import android.widget.TextView
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.shadows.ShadowDialog
import java.time.Duration

@RunWith(RobolectricTestRunner::class)
class NativeServerConfirmationTest {
    private val activity = Robolectric.buildActivity(Activity::class.java).setup().get()

    /** A normal permission: a device grants it at install, Robolectric does not. */
    @Before
    fun grantThePermission() = shadowOf(activity.application).grantPermissions(HIDE_OVERLAY_WINDOWS)

    private fun answer(action: (AlertDialog) -> Unit): Pair<Boolean, String?> = runBlocking {
        ShadowDialog.reset()
        val result = async(Dispatchers.Unconfined) {
            NativeServerConfirmation { activity }.confirm(listOf(ServerToConfirm("nas.local:8443", true), ServerToConfirm("nas.ts.net", false)))
        }
        shadowOf(activity.mainLooper).idle()
        val dialog = ShadowDialog.getLatestDialog() as AlertDialog?
        val message = dialog?.findViewById<TextView>(android.R.id.message)?.text?.toString()
        shadowOf(activity.mainLooper).idleFor(Duration.ofSeconds(2))
        dialog?.let(action)
        shadowOf(activity.mainLooper).idle()
        result.await() to message
    }

    @Test
    fun showsTheHostsAndReturnsTrueWhenAccepted() {
        val (accepted, message) = answer { it.getButton(DialogInterface.BUTTON_POSITIVE).performClick() }

        assertEquals(true, accepted)
        assertEquals(true, message.orEmpty().contains("nas.local:8443") && message.orEmpty().contains("nas.ts.net"))
    }

    @Test
    fun returnsFalseWhenCancelledOrDismissed() = assertEquals(
        listOf(false, false),
        listOf(
            answer { it.getButton(DialogInterface.BUTTON_NEGATIVE).performClick() }.first,
            answer { it.cancel() }.first,
        ),
    )

    @Test
    fun returnsFalseWhenTheActivityIsDestroyedWithTheDialogOpen() = runBlocking {
        val controller = Robolectric.buildActivity(Activity::class.java).setup()
        val result = async(Dispatchers.Unconfined) {
            NativeServerConfirmation { controller.get() }.confirm(listOf(ServerToConfirm("nas.local", true)))
        }
        shadowOf(activity.mainLooper).idle()

        controller.pause().stop().destroy()
        shadowOf(activity.mainLooper).idle()

        assertEquals(false, result.await())
    }

    @Test
    fun returnsFalseWithoutAnActivity() =
        assertEquals(false, runBlocking { NativeServerConfirmation { null }.confirm(listOf(ServerToConfirm("nas.local", true))) })

    private fun withOpenDialog(assertions: (AlertDialog) -> Unit) = runBlocking {
        ShadowDialog.reset()
        val result = async(Dispatchers.Unconfined) {
            NativeServerConfirmation { activity }.confirm(
                listOf(ServerToConfirm("nas.local", false), ServerToConfirm("nas.ts.net", true)),
            )
        }
        shadowOf(activity.mainLooper).idle()
        val dialog = ShadowDialog.getLatestDialog() as AlertDialog
        assertions(dialog)
        dialog.cancel()
        shadowOf(activity.mainLooper).idle()
        result.await()
    }

    @Test
    fun labelsEachServerAsPrimaryOrAlternativeAndSaysIfItWasNotReached() {
        withOpenDialog { dialog ->
            val message = dialog.findViewById<TextView>(android.R.id.message)!!.text.toString()

            assertEquals(
                true,
                "Principal (sin comprobar): nas.local\nAlternativa: nas.ts.net" in message,
            )
        }
    }

    @Test
    fun acceptingIsOnlyPossibleAfterAMoment() {
        withOpenDialog { dialog ->
            val accept = dialog.getButton(DialogInterface.BUTTON_POSITIVE)
            val atOnce = accept.isEnabled
            shadowOf(activity.mainLooper).idleFor(Duration.ofMillis(1100))

            assertEquals(false to true, atOnce to accept.isEnabled)
        }
    }

    @Test
    fun ignoresTouchesThroughAnotherWindow() {
        withOpenDialog { dialog ->
            assertEquals(true, dialog.window!!.decorView.filterTouchesWhenObscured)
        }
    }

    @Test
    fun hidesTheOverlaysOfOtherApps() {
        withOpenDialog { dialog ->
            val attributes = dialog.window!!.attributes
            val flags = attributes.javaClass.getField("privateFlags").getInt(attributes)

            // SYSTEM_FLAG_HIDE_NON_SYSTEM_OVERLAY_WINDOWS, hidden in the SDK.
            assertEquals(true, flags and 0x00080000 != 0)
        }
    }
}
