package app.devicecloud.backup.platform

import android.app.Notification
import android.app.PendingIntent
import android.content.Context
import app.devicecloud.engine.platform.AlertKind
import app.devicecloud.engine.platform.EngineAlert
import app.devicecloud.engine.platform.Notifier
import app.devicecloud.engine.platform.RunProgress

/** Local alerts and the notification of the run in progress (§10). */
class AndroidNotifier(private val context: Context) : Notifier {
    override fun alert(alert: EngineAlert) = Unit

    override fun clear(kind: AlertKind, key: String) = Unit

    /** False when the permission or the channel of [kind] keeps the alert from showing. */
    fun canShow(kind: AlertKind): Boolean = true

    /** For the foreground service or the UIDT job; [stop] is what «Detener» triggers. */
    fun progressNotification(progress: RunProgress, jobName: String?, stop: PendingIntent): Notification =
        Notification.Builder(context, CHANNEL_PROGRESS).build()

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
