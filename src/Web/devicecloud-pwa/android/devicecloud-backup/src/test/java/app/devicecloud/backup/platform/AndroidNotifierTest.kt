package app.devicecloud.backup.platform

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Intent
import app.devicecloud.engine.platform.AlertKind
import app.devicecloud.engine.platform.EngineAlert
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.RunProgress
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf

private const val JOB = "3f2b8c1e-9a4d-4e6b-8f21-0c5d7e9a1b23"
private const val OTHER_JOB = "7d1a4b9c-2e3f-4a5b-9c6d-8e7f0a1b2c3d"
private const val RUN = "0a9b8c7d-6e5f-4d3c-8b2a-1f0e9d8c7b6a"

@RunWith(RobolectricTestRunner::class)
class AndroidNotifierTest {
    private val manager = app().getSystemService(NotificationManager::class.java)
    private val notifier = AndroidNotifier(app())

    private fun failed(job: String = JOB) = EngineAlert(AlertKind.RunFailed, job, jobId = job, jobName = "Fotos")

    private fun shown(kind: AlertKind, key: String): Notification? =
        shadowOf(manager).getNotification(AndroidNotifier.tagOf(kind, key), AndroidNotifier.ALERT_NOTIFICATION_ID)

    private fun Notification.texts(): String =
        listOf(Notification.EXTRA_TITLE, Notification.EXTRA_TEXT, Notification.EXTRA_BIG_TEXT, Notification.EXTRA_SUB_TEXT)
            .mapNotNull { extras.getCharSequence(it)?.toString() }
            .joinToString(" ")

    @Test
    fun createsTheThreeChannelsWithTheirImportance() {
        assertEquals(
            listOf(
                Triple("backup_alerts", "Avisos de copia", NotificationManager.IMPORTANCE_DEFAULT),
                Triple("backup_progress", "Copia en curso", NotificationManager.IMPORTANCE_LOW),
                Triple("app_updates", "Actualizaciones", NotificationManager.IMPORTANCE_LOW),
            ).sortedBy { it.first },
            manager.notificationChannels.map { Triple(it.id, it.name.toString(), it.importance) }.sortedBy { it.first },
        )
    }

    @Test
    fun eachKindGoesToItsChannel() {
        AlertKind.entries.forEach { notifier.alert(EngineAlert(it, "k", jobId = JOB, runId = RUN)) }

        assertEquals(
            listOf("backup_alerts", "backup_alerts", "backup_alerts", "backup_alerts", "app_updates"),
            AlertKind.entries.map { shown(it, "k")?.channelId },
        )
    }

    @Test
    fun theLockScreenVersionSaysNothingAboutTheJob() {
        notifier.alert(failed())

        assertTrue("the alert is not shown", shown(AlertKind.RunFailed, JOB) != null)
        val notification = shown(AlertKind.RunFailed, JOB)!!
        assertEquals(Notification.VISIBILITY_PRIVATE, notification.visibility)
        assertTrue(notification.texts().contains("Fotos"))
        assertEquals("Device Cloud: hay un aviso de copia", notification.publicVersion.texts())
    }

    @Test
    fun alertsOfDifferentJobsAndKindsDoNotReplaceEachOtherAndClearRemovesOnlyItsOwn() {
        notifier.alert(failed())
        notifier.alert(failed(OTHER_JOB))
        notifier.alert(EngineAlert(AlertKind.MassDeletionPending, JOB, jobId = JOB, runId = RUN))

        notifier.clear(AlertKind.RunFailed, JOB)

        assertEquals(
            listOf(false, true, true),
            listOf(
                shown(AlertKind.RunFailed, JOB) != null,
                shown(AlertKind.RunFailed, OTHER_JOB) != null,
                shown(AlertKind.MassDeletionPending, JOB) != null,
            ),
        )
    }

    @Test
    fun tappingOpensARouteOfTheClosedListWithAnImmutableExplicitIntent() {
        AlertKind.entries.forEach { notifier.alert(EngineAlert(it, "k", jobId = JOB, runId = RUN)) }

        val intents = AlertKind.entries.map { kind ->
            val pending = shown(kind, "k")?.contentIntent?.let { shadowOf(it) }
            assertTrue("$kind has no intent", pending != null)
            assertTrue("$kind is mutable", pending!!.flags and PendingIntent.FLAG_IMMUTABLE != 0)
            pending.savedIntent
        }

        assertEquals(List(5) { ShellRoute.SHELL_ACTIVITY }, intents.map { it.component?.className })
        assertEquals(List(5) { null }, intents.map { it.data })
        assertEquals(
            listOf("job-runs", "pending-deletions", "relink", "update", "update"),
            intents.map { it.getStringExtra(ShellRoute.EXTRA_ROUTE) },
        )
        assertEquals(listOf(JOB, JOB, null, null, null), intents.map { it.getStringExtra(ShellRoute.EXTRA_JOB_ID) })
        assertEquals(listOf(RUN, RUN, null, null, null), intents.map { it.getStringExtra(ShellRoute.EXTRA_RUN_ID) })
        assertEquals("intents of different alerts must differ", 5, intents.map { it.identifier }.toSet().size)
    }

    @Test
    fun theDeletionsAlertSaysHowManyWaitAndKeepsThePublicVersionQuiet() {
        notifier.alert(EngineAlert(AlertKind.MassDeletionPending, "one", jobId = JOB, jobName = "Fotos", count = 1))
        notifier.alert(EngineAlert(AlertKind.MassDeletionPending, "many", jobId = JOB, jobName = "Fotos", count = 150))

        assertEquals(
            listOf("1 borrado espera tu confirmación Fotos", "150 borrados esperan tu confirmación Fotos"),
            listOf("one", "many").map { shown(AlertKind.MassDeletionPending, it)!!.texts() },
        )
        assertEquals(
            "Device Cloud: hay un aviso de copia",
            shown(AlertKind.MassDeletionPending, "many")!!.publicVersion.texts(),
        )
    }

    @Test
    fun anIdThatIsNotAUuidOpensTheDeviceStatusWithoutIt() {
        notifier.alert(EngineAlert(AlertKind.RunFailed, "k", jobId = "https://evil.example/x"))

        val intent: Intent? = shown(AlertKind.RunFailed, "k")?.contentIntent?.let { shadowOf(it).savedIntent }
        assertEquals("device-status", intent?.getStringExtra(ShellRoute.EXTRA_ROUTE))
        assertEquals(null, intent?.getStringExtra(ShellRoute.EXTRA_JOB_ID))
    }

    @Test
    fun withoutThePermissionNothingIsShownNorFailsAndTheStateSaysSo() {
        shadowOf(manager).setNotificationsEnabled(false)

        notifier.alert(failed())

        assertFalse(notifier.canShow(AlertKind.RunFailed))
        assertEquals(0, shadowOf(manager).size())
    }

    @Test
    fun aChannelTurnedOffByTheUserStaysSilentAndTheOthersKeepWorking() {
        manager.deleteNotificationChannel(AndroidNotifier.CHANNEL_ALERTS)
        manager.createNotificationChannel(
            NotificationChannel(AndroidNotifier.CHANNEL_ALERTS, "Avisos de copia", NotificationManager.IMPORTANCE_NONE),
        )

        notifier.alert(failed())
        notifier.alert(EngineAlert(AlertKind.UpdateAvailable, "2.0.0"))

        assertEquals(listOf(false, true), listOf(AlertKind.RunFailed, AlertKind.UpdateAvailable).map { notifier.canShow(it) })
        assertEquals(null, shown(AlertKind.RunFailed, JOB))
        assertTrue(shown(AlertKind.UpdateAvailable, "2.0.0") != null)
    }

    @Test
    fun theProgressNotificationHasTheDetailsAStopActionAndAQuietPublicVersion() {
        val stop = PendingIntent.getBroadcast(app(), 0, Intent("stop").setPackage(app().packageName), PendingIntent.FLAG_IMMUTABLE)

        val notification = notifier.progressNotification(
            RunProgress(JOB, RunPhase.Uploading, filesDone = 3, filesTotal = 10, bytesDone = 0, bytesTotal = null),
            "Fotos",
            stop,
        )

        assertEquals("backup_progress", notification.channelId)
        assertEquals("Fotos Subiendo · 3 de 10 ficheros · 0 B", notification.texts())
        assertEquals(listOf("Detener" to stop), notification.actions.orEmpty().map { it.title.toString() to it.actionIntent })
        assertEquals(Notification.VISIBILITY_PRIVATE, notification.visibility)
        assertEquals("Device Cloud: copia en curso", notification.publicVersion?.texts())
        assertEquals("device-status", shadowOf(notification.contentIntent).savedIntent.getStringExtra(ShellRoute.EXTRA_ROUTE))
    }
}
