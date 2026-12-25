package app.devicecloud.backup.platform

import android.content.Intent
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

@RunWith(RobolectricTestRunner::class)
class ShellRouteTest {
    /** Otherwise a notification tapped during the sign-in would stack a second shell on top of it. */
    @Test
    fun aRouteReusesTheShellAlreadyInTheTask() {
        val flags = ShellRoute(ShellRoute.RELINK).intent("app.devicecloud.android", "relink").flags
        val expected = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP or
            Intent.FLAG_ACTIVITY_SINGLE_TOP

        assertEquals(expected, flags and expected)
    }
}
