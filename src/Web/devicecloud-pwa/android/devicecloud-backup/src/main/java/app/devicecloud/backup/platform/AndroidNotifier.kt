package app.devicecloud.backup.platform

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.graphics.drawable.Icon
import android.text.format.Formatter
import app.devicecloud.backup.R
import app.devicecloud.engine.platform.AlertKind
import app.devicecloud.engine.platform.EngineAlert
import app.devicecloud.engine.platform.Notifier
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.RunProgress

/**
 * Local alerts and the notification of the run in progress (§10). Without the permission, or with the channel
 * off, an alert is dropped without failing. When to alert, and how often, is the caller's business.
 */
class AndroidNotifier(private val context: Context) : Notifier {
    private val manager = context.getSystemService(NotificationManager::class.java)

    init {
        // Creating a channel that exists leaves what the user chose for it.
        manager.createNotificationChannels(
            listOf(
                channel(CHANNEL_PROGRESS, R.string.channel_progress, NotificationManager.IMPORTANCE_LOW),
                channel(CHANNEL_ALERTS, R.string.channel_alerts, NotificationManager.IMPORTANCE_DEFAULT),
                channel(CHANNEL_UPDATES, R.string.channel_updates, NotificationManager.IMPORTANCE_LOW),
            ),
        )
    }

    override fun alert(alert: EngineAlert) {
        if (!canShow(alert.kind)) return
        val tag = tagOf(alert.kind, alert.key)
        val channel = channelOf(alert.kind)
        val notification = Notification.Builder(context, channel)
            .setSmallIcon(android.R.drawable.stat_notify_error)
            .setContentTitle(titleOf(alert))
            .setContentText(alert.jobName)
            .setContentIntent(open(routeOf(alert), tag))
            .setAutoCancel(true)
            .setOnlyAlertOnce(true)
            .setVisibility(Notification.VISIBILITY_PRIVATE)
            .setPublicVersion(publicVersion(channel, R.string.alert_public))
            .build()
        manager.notify(tag, ALERT_NOTIFICATION_ID, notification)
    }

    override fun clear(kind: AlertKind, key: String) = manager.cancel(tagOf(kind, key), ALERT_NOTIFICATION_ID)

    /** False when the permission or the channel of [kind] keeps the alert from showing. */
    fun canShow(kind: AlertKind): Boolean = manager.areNotificationsEnabled() &&
        manager.getNotificationChannel(channelOf(kind))?.importance != NotificationManager.IMPORTANCE_NONE

    /** For the foreground service or the UIDT job; [stop] is what «Detener» triggers. */
    fun progressNotification(progress: RunProgress, jobName: String?, stop: PendingIntent): Notification {
        val icon = Icon.createWithResource(context, android.R.drawable.ic_menu_close_clear_cancel)
        return Notification.Builder(context, CHANNEL_PROGRESS)
            .setSmallIcon(android.R.drawable.stat_sys_upload)
            .setContentTitle(jobName ?: context.getString(R.string.channel_progress))
            .setContentText(describe(progress))
            .setContentIntent(open(ShellRoute(ShellRoute.DEVICE_STATUS), CHANNEL_PROGRESS))
            .addAction(Notification.Action.Builder(icon, context.getString(R.string.progress_stop), stop).build())
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setVisibility(Notification.VISIBILITY_PRIVATE)
            .setPublicVersion(publicVersion(CHANNEL_PROGRESS, R.string.progress_public))
            .build()
    }

    private fun describe(progress: RunProgress): String {
        fun size(bytes: Long) = Formatter.formatShortFileSize(context, bytes)
        val files = progress.filesTotal
            ?.let { context.getString(R.string.progress_files_of, progress.filesDone, it) }
            ?: context.getString(R.string.progress_files, progress.filesDone)
        val bytes = progress.bytesTotal
            ?.let { context.getString(R.string.progress_bytes_of, size(progress.bytesDone), size(it)) }
            ?: size(progress.bytesDone)
        return "${context.getString(phaseOf(progress.phase))} · $files · $bytes"
    }

    private fun channel(id: String, name: Int, importance: Int) =
        NotificationChannel(id, context.getString(name), importance)

    private fun publicVersion(channel: String, title: Int) = Notification.Builder(context, channel)
        .setSmallIcon(android.R.drawable.stat_sys_warning)
        .setContentTitle(context.getString(title))
        .build()

    private fun open(route: ShellRoute, identifier: String) = PendingIntent.getActivity(
        context,
        0,
        route.intent(context.packageName, identifier),
        PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
    )

    /** A route that needs an id and does not get a valid one falls back to the status of the Device. */
    private fun routeOf(alert: EngineAlert): ShellRoute = when (alert.kind) {
        AlertKind.RunFailed -> jobRoute(ShellRoute.JOB_RUNS, alert.jobId, alert.runId)
        AlertKind.MassDeletionPending -> jobRoute(ShellRoute.PENDING_DELETIONS, alert.jobId, alert.runId)
        AlertKind.RelinkRequired -> ShellRoute(ShellRoute.RELINK)
        AlertKind.ProtocolUnsupported, AlertKind.UpdateAvailable -> ShellRoute(ShellRoute.UPDATE)
    }

    private fun jobRoute(name: String, jobId: String?, runId: String? = null) =
        if (ShellRoute.isId(jobId)) ShellRoute(name, jobId, runId) else ShellRoute(ShellRoute.DEVICE_STATUS)

    private fun channelOf(kind: AlertKind) = if (kind == AlertKind.UpdateAvailable) CHANNEL_UPDATES else CHANNEL_ALERTS

    private fun titleOf(alert: EngineAlert): String = when (alert.kind) {
        AlertKind.RunFailed -> context.getString(R.string.alert_run_failed)
        AlertKind.MassDeletionPending -> (alert.count ?: 0).let {
            context.resources.getQuantityString(R.plurals.alert_deletions_pending, it, it)
        }
        AlertKind.RelinkRequired -> context.getString(R.string.alert_relink)
        AlertKind.ProtocolUnsupported -> context.getString(R.string.alert_protocol)
        AlertKind.UpdateAvailable -> context.getString(R.string.alert_update)
    }

    private fun phaseOf(phase: RunPhase) = when (phase) {
        RunPhase.Scanning -> R.string.phase_scanning
        RunPhase.Planning, RunPhase.Closing -> R.string.phase_planning
        RunPhase.Uploading -> R.string.phase_uploading
        RunPhase.Completing -> R.string.phase_completing
        RunPhase.Done -> R.string.phase_done
        RunPhase.Failed -> R.string.phase_failed
        RunPhase.Cancelled -> R.string.phase_cancelled
    }

    companion object {
        const val CHANNEL_PROGRESS = "backup_progress"
        const val CHANNEL_ALERTS = "backup_alerts"
        const val CHANNEL_UPDATES = "app_updates"

        const val ALERT_NOTIFICATION_ID = 2
        const val PROGRESS_NOTIFICATION_ID = 1

        /** Unique for each kind and key, so one alert never replaces or clears another. */
        fun tagOf(kind: AlertKind, key: String): String = "${kind.name}:$key"
    }
}
