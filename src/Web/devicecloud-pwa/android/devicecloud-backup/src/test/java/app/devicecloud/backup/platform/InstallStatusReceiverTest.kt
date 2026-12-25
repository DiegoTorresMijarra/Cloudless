package app.devicecloud.backup.platform

import android.app.Application
import android.content.Intent
import android.content.pm.PackageInstaller
import androidx.test.core.app.ApplicationProvider
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf

@RunWith(RobolectricTestRunner::class)
class InstallStatusReceiverTest {
    private val application = ApplicationProvider.getApplicationContext<Application>()

    private fun receive(status: Int) = InstallStatusReceiver().onReceive(
        application,
        Intent()
            .putExtra(PackageInstaller.EXTRA_STATUS, status)
            .putExtra(Intent.EXTRA_INTENT, Intent("android.content.pm.action.CONFIRM_INSTALL")),
    )

    @Test
    fun theDialogOfTheSystemIsShownWhenItAsksForTheUser() {
        receive(PackageInstaller.STATUS_PENDING_USER_ACTION)

        val started = shadowOf(application).nextStartedActivity
        assertEquals("android.content.pm.action.CONFIRM_INSTALL", started?.action)
        assertTrue((started?.flags ?: 0) and Intent.FLAG_ACTIVITY_NEW_TASK != 0)
    }

    @Test
    fun aFailedInstallStartsNothing() {
        receive(PackageInstaller.STATUS_FAILURE_ABORTED)
        // The extra intent is only obeyed when the system asks for the user.
        assertNull(shadowOf(application).nextStartedActivity)

        receive(PackageInstaller.STATUS_PENDING_USER_ACTION)
        assertEquals("android.content.pm.action.CONFIRM_INSTALL", shadowOf(application).nextStartedActivity?.action)
    }
}
