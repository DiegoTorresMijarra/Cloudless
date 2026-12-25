package app.devicecloud.backup.platform

import android.Manifest
import android.app.NotificationChannel
import android.app.NotificationManager
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import android.os.SystemClock
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import app.devicecloud.engine.platform.AlertKind
import app.devicecloud.engine.platform.EngineAlert
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assume.assumeTrue
import org.junit.FixMethodOrder
import org.junit.Test
import org.junit.runner.RunWith
import org.junit.runners.MethodSorters

/** Against the real notification service. The order matters: a granted permission is not revoked again. */
@RunWith(AndroidJUnit4::class)
@FixMethodOrder(MethodSorters.NAME_ASCENDING)
class AndroidNotifierDeviceTest {
    private val context = ApplicationProvider.getApplicationContext<Context>()
    private val manager = context.getSystemService(NotificationManager::class.java)

    private fun shown(): List<String?> = manager.activeNotifications.map { it.tag }

    /** Posting is asynchronous: waits for [tag] to show up. */
    private fun awaitShown(tag: String) {
        val deadline = SystemClock.elapsedRealtime() + 10_000
        while (tag !in shown()) {
            check(SystemClock.elapsedRealtime() < deadline) { "$tag never showed" }
            Thread.yield()
        }
    }

    @Test
    fun aDeniedPermissionDropsTheAlertWithoutFailing() {
        assumeTrue(Build.VERSION.SDK_INT >= 33)
        assumeTrue(context.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
        val notifier = AndroidNotifier(context)

        notifier.alert(EngineAlert(AlertKind.RunFailed, "denied"))

        assertFalse(notifier.canShow(AlertKind.RunFailed))
        assertEquals(emptyList<String?>(), shown())
    }

    /** Named to run after the denied one: this grants the permission, and revoking it would kill the process. */
    @Test
    fun theChannelTurnedOffStaysSilentAndTheOthersKeepWorking() {
        if (Build.VERSION.SDK_INT >= 33) {
            InstrumentationRegistry.getInstrumentation().uiAutomation
                .grantRuntimePermission(context.packageName, Manifest.permission.POST_NOTIFICATIONS)
        }
        val notifier = AndroidNotifier(context)
        // An app may lower the importance of a channel the user has not touched.
        manager.createNotificationChannel(
            NotificationChannel(AndroidNotifier.CHANNEL_ALERTS, "Avisos de copia", NotificationManager.IMPORTANCE_NONE),
        )

        notifier.alert(EngineAlert(AlertKind.RunFailed, "off"))
        notifier.alert(EngineAlert(AlertKind.UpdateAvailable, "on"))

        awaitShown(AndroidNotifier.tagOf(AlertKind.UpdateAvailable, "on"))
        assertFalse(notifier.canShow(AlertKind.RunFailed))
        assertEquals(listOf(AndroidNotifier.tagOf(AlertKind.UpdateAvailable, "on")), shown())
    }
}
