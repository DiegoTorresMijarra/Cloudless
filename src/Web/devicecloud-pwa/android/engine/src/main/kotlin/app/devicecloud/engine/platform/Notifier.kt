package app.devicecloud.engine.platform

/** Local alerts (§10). [key] avoids repeating one: Job, run or version, depending on the kind. */
enum class AlertKind { RunFailed, MassDeletionPending, RelinkRequired, ProtocolUnsupported, UpdateAvailable }

data class EngineAlert(
    val kind: AlertKind,
    val key: String,
    val jobId: String? = null,
    val runId: String? = null,
    val jobName: String? = null,
    /** How many deletions wait for the confirmation of the user. */
    val count: Int? = null,
)

interface Notifier {
    fun alert(alert: EngineAlert)
    fun clear(kind: AlertKind, key: String)
}
