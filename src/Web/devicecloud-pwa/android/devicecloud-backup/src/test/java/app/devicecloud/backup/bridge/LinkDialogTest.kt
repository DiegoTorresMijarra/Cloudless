package app.devicecloud.backup.bridge

import android.Manifest
import android.app.Activity
import android.app.AlertDialog
import android.app.Application
import android.content.DialogInterface
import android.os.Looper
import android.widget.TextView
import androidx.test.core.app.ApplicationProvider
import app.devicecloud.engine.session.UnlinkMode
import java.time.Duration
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.shadows.ShadowDialog

@RunWith(RobolectricTestRunner::class)
class LinkDialogTest {
    private fun activity(): Activity {
        shadowOf(ApplicationProvider.getApplicationContext<Application>())
            .grantPermissions(Manifest.permission.HIDE_OVERLAY_WINDOWS)
        return Robolectric.buildActivity(Activity::class.java).setup().get()
    }

    private fun ask(question: LinkQuestion, check: (AlertDialog) -> Unit): Boolean? {
        val activity = activity()
        val answer = CoroutineScope(Dispatchers.Unconfined).async { NativeLinkConfirmation { activity }.confirm(question) }
        shadowOf(Looper.getMainLooper()).idle()
        val dialog = ShadowDialog.getLatestDialog() as? AlertDialog
        check(requireNotNull(dialog) { "No dialog was shown." })
        shadowOf(Looper.getMainLooper()).idle()
        return runBlocking { if (answer.isCompleted) answer.await() else null }
    }

    private fun AlertDialog.message() = findViewById<TextView>(android.R.id.message).text.toString()

    @Test
    fun namesTheDeviceTheAccountAndTheHost() {
        var message = ""
        var early: Boolean? = null

        val accepted = ask(LinkQuestion.Link("Galaxy de Lucía", "Lucía (lucia)", "nas.local")) {
            message = it.message()
            val accept = it.getButton(DialogInterface.BUTTON_POSITIVE)
            early = accept.isEnabled
            shadowOf(Looper.getMainLooper()).idleFor(Duration.ofSeconds(2))
            accept.performClick()
        }

        assertEquals(
            "Cuenta: Lucía (lucia)\nServidor: nas.local\nEste móvil: Galaxy de Lucía\n\n¿Hacer copias para esta cuenta?",
            message,
        )
        assertEquals(false to true, early to accepted)
    }

    /** A right-to-left text stays inside its own isolate and cannot take the line or the label with it. */
    @Test
    fun isolatesRightToLeftText() {
        var message = ""

        ask(LinkQuestion.Link("\u05d0\u05d1", "\u05d2\u05d3", "nas.local")) {
            message = it.message()
            it.getButton(DialogInterface.BUTTON_NEGATIVE).performClick()
        }

        assertTrue(message, "Cuenta: \u200e\u202b\u05d2\u05d3\u202c\u200e\n" in message)
        assertTrue(message, "Este móvil: \u200e\u202b\u05d0\u05d1\u202c\u200e\n" in message)
    }

    @Test
    fun whatLooksBlankCountsAsEmpty() {
        for (blank in listOf("\u3164", "\u2800\u2800", "\u115f\u1160\uffa0", "\u034f", "\u0301\u0301")) {
            assertEquals(blank.map { it.code.toString(16) }.toString(), "", displayable(blank))
        }
        assertEquals("a b", displayable("a\u3164\u2800b"))
    }

    @Test
    fun doesNotLetMarksPileUp() {
        assertEquals("a\u0301\u0301\u0301b", displayable("a" + "\u0301".repeat(40) + "b"))
    }

    @Test
    fun warnsThatALocalUnlinkLeavesTheDeviceInTheServer() {
        var message = ""

        val accepted = ask(LinkQuestion.Unlink(UnlinkMode.Local, "nas.local")) {
            message = it.message()
            it.getButton(DialogInterface.BUTTON_NEGATIVE).performClick()
        }

        assertTrue(message, "seguirá activo" in message && "nas.local" in message)
        assertEquals(false, accepted)
    }

    @Test
    fun answersNoWithoutAScreen() = runBlocking {
        assertFalse(NativeLinkConfirmation { null }.confirm(LinkQuestion.Unlink(UnlinkMode.Relink, "nas.local")))
    }

    @Test
    fun showsTextFromOutsideAsOneShortLine() {
        assertEquals("a b c", displayable("  a\r\n\u2028b\u0000\u200B\u202E\u2066 c  "))
        assertEquals("Lucía (admin) x", displayable("Lucía» (admin) «x").replace("  ", " "))
        assertEquals("aaaa…", displayable("a".repeat(100), 5))
        assertEquals("📱📱…", displayable("📱📱📱📱", 3))
    }
}
