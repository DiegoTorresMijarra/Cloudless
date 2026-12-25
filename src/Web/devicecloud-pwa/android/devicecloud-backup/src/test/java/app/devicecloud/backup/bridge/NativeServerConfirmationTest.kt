package app.devicecloud.backup.bridge

import android.app.Activity
import android.app.AlertDialog
import android.content.DialogInterface
import android.widget.TextView
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.shadows.ShadowDialog

@RunWith(RobolectricTestRunner::class)
class NativeServerConfirmationTest {
    private val activity = Robolectric.buildActivity(Activity::class.java).setup().get()

    private fun answer(action: (AlertDialog) -> Unit): Pair<Boolean, String?> = runBlocking {
        ShadowDialog.reset()
        val result = async(Dispatchers.Unconfined) {
            NativeServerConfirmation { activity }.confirm(listOf("nas.local:8443", "nas.ts.net"))
        }
        shadowOf(activity.mainLooper).idle()
        val dialog = ShadowDialog.getLatestDialog() as AlertDialog?
        val message = dialog?.findViewById<TextView>(android.R.id.message)?.text?.toString()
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
            NativeServerConfirmation { controller.get() }.confirm(listOf("nas.local"))
        }
        shadowOf(activity.mainLooper).idle()

        controller.pause().stop().destroy()
        shadowOf(activity.mainLooper).idle()

        assertEquals(false, result.await())
    }

    @Test
    fun returnsFalseWithoutAnActivity() =
        assertEquals(false, runBlocking { NativeServerConfirmation { null }.confirm(listOf("nas.local")) })
}
