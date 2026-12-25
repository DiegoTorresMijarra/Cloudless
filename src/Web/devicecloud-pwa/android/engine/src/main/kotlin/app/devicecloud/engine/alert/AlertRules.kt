package app.devicecloud.engine.alert

import app.devicecloud.engine.platform.AlertKind
import app.devicecloud.engine.platform.AlertState
import app.devicecloud.engine.platform.EngineAlert
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.Notifier
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.run.JOB_FAILURES
import app.devicecloud.engine.run.PENDING_DELETIONS
import app.devicecloud.engine.run.QUOTA_EXCEEDED
import app.devicecloud.engine.session.CredentialNotLoaded
import app.devicecloud.engine.session.SessionState
import java.time.Duration
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import org.json.JSONArray
import org.json.JSONException
import org.json.JSONObject

/**
 * Which local alerts the phone shows (§10), read from what the store holds, so that it can be called
 * as often as wanted and by any process: it shows what is new and takes back what is resolved.
 */
class AlertRules(
    private val store: EngineStateStore,
    private val clock: EngineClock,
    private val notifier: Notifier,
    private val appVersion: String,
    private val sessionState: suspend () -> SessionState?,
) {
    private val one = Mutex()

    suspend fun evaluate() = one.withLock {
        val session = try {
            sessionState()
        } catch (_: CredentialNotLoaded) {
            null
        }
        // Shown inside the transaction: a process that dies in between shows the same one again,
        // which replaces itself, instead of losing it.
        store.transaction {
            val shown = shown()
            takeBackWhatIsGone(shown)
            jobs().forEach { job ->
                val name = JSONObject(job.json).optString("name")
                failedRun(job.jobId, name, shown)
                stuck(job.jobId, name, shown)
                pendingDeletions(job.jobId, name, shown)
            }
            relink(session, shown)
            protocol(shown)
            putConfig(SHOWN, JSONArray(shown.map { "${it.first.name}:${it.second}" }).toString())
        }
    }

    /** A Job or a run that is no longer there: unlinked, another account, or deleted on the server. */
    private fun StateTransaction.takeBackWhatIsGone(shown: Shown) {
        val jobs = jobs().mapTo(HashSet()) { it.jobId }
        shown.takeBack { kind, key ->
            when (kind) {
                AlertKind.RunFailed -> key !in jobs
                AlertKind.MassDeletionPending -> run(key)?.jobId !in jobs
                else -> false
            }
        }
    }

    /** Page by page: what is looked for is nearly always among the newest. */
    private fun StateTransaction.newestRun(jobId: String, matches: (LocalRun) -> Boolean): LocalRun? {
        var offset = 0
        do {
            val page = runs(jobId, offset, RUNS_PAGE)
            page.firstOrNull(matches)?.let { return it }
            offset += page.size
        } while (page.size == RUNS_PAGE)
        return null
    }

    private fun StateTransaction.failedRun(jobId: String, jobName: String, shown: Shown) {
        val latest = newestRun(jobId) { it.phase.isFinal && !it.wasStopped() } ?: return
        val seen = "$SEEN_RUN$jobId"
        if (config(seen) == latest.id) return
        putConfig(seen, latest.id)
        if (latest.phase == RunPhase.Done && !latest.leftFilesForQuota()) {
            shown.takeBack { kind, key -> kind == AlertKind.RunFailed && key == jobId }
            return
        }
        alertFailure(jobId, latest.serverRunId, jobName, shown)
    }

    /** A Job that fails slice after slice may never end a run: it alerts as a failed one. */
    private fun StateTransaction.stuck(jobId: String, jobName: String, shown: Shown) {
        if ((config(JOB_FAILURES + jobId)?.toIntOrNull() ?: 0) >= STUCK_SLICES) alertFailure(jobId, null, jobName, shown)
    }

    private fun StateTransaction.alertFailure(jobId: String, runId: String?, jobName: String, shown: Shown) {
        val last = alertState(AlertKind.RunFailed, jobId)?.lastShownAt
        if (last != null && Duration.between(last, clock.wallNow()).abs() < ONE_PER_JOB) return
        show(EngineAlert(AlertKind.RunFailed, jobId, jobId = jobId, runId = runId, jobName = jobName), shown)
    }

    private fun StateTransaction.pendingDeletions(jobId: String, jobName: String, shown: Shown) {
        // Only a run that closed its plan knows how many are waiting.
        val closed = newestRun(jobId) { it.stats()?.has(PENDING_DELETIONS) == true } ?: return
        val count = closed.stats()?.optInt(PENDING_DELETIONS) ?: 0
        shown.takeBack { kind, key ->
            kind == AlertKind.MassDeletionPending && run(key)?.jobId == jobId && (key != closed.id || count == 0)
        }
        if (count > 0 && alertState(AlertKind.MassDeletionPending, closed.id) == null) {
            val alert = EngineAlert(
                AlertKind.MassDeletionPending, closed.id,
                jobId = jobId, runId = closed.serverRunId, jobName = jobName, count = count,
            )
            show(alert, shown)
        }
    }

    private fun StateTransaction.relink(session: SessionState?, shown: Shown) {
        when (session) {
            SessionState.RelinkRequired ->
                if (alertState(AlertKind.RelinkRequired, DEVICE) == null) {
                    show(EngineAlert(AlertKind.RelinkRequired, DEVICE), shown)
                }
            SessionState.Active, SessionState.CredentialNotPersisted, SessionState.None ->
                if (alertState(AlertKind.RelinkRequired, DEVICE) != null) {
                    deleteAlertState(AlertKind.RelinkRequired, DEVICE)
                    shown.takeBack { kind, _ -> kind == AlertKind.RelinkRequired }
                }
            // Nothing is known, or the link is half made: what is shown stays.
            else -> Unit
        }
    }

    private fun StateTransaction.protocol(shown: Shown) {
        val refused = protocolRefused(appVersion)
        shown.takeBack { kind, key -> kind == AlertKind.ProtocolUnsupported && (!refused || key != appVersion) }
        if (!refused) return
        if (alertState(AlertKind.ProtocolUnsupported, appVersion) == null) {
            show(EngineAlert(AlertKind.ProtocolUnsupported, appVersion), shown)
        } else {
            // Shown by the check for updates, so it is taken back here all the same.
            shown.add(AlertKind.ProtocolUnsupported to appVersion)
        }
    }

    private fun StateTransaction.show(alert: EngineAlert, shown: Shown) {
        notifier.alert(alert)
        putAlertState(AlertState(alert.kind, alert.key, clock.wallNow()))
        shown.add(alert.kind to alert.key)
    }

    private fun StateTransaction.shown(): Shown {
        val saved = config(SHOWN)?.let { JSONArray(it) } ?: return LinkedHashSet()
        return (0 until saved.length()).map { saved.getString(it) }.mapTo(LinkedHashSet()) {
            AlertKind.valueOf(it.substringBefore(':')) to it.substringAfter(':')
        }
    }

    private fun Shown.takeBack(resolved: (AlertKind, String) -> Boolean) {
        val gone = filter { resolved(it.first, it.second) }
        gone.forEach { notifier.clear(it.first, it.second) }
        removeAll(gone.toSet())
    }

    private fun LocalRun.wasStopped() =
        phase == RunPhase.Cancelled || (phase == RunPhase.Failed && endReason in STOPPED)

    private fun LocalRun.stats(): JSONObject? = statsJson?.let { JSONObject(it) }

    private fun LocalRun.leftFilesForQuota(): Boolean {
        val issues = stats()?.optJSONObject("report")?.optJSONArray("issues") ?: return false
        return (0 until issues.length()).any { issues.getJSONObject(it).optString("code") == QUOTA_EXCEEDED }
    }

    internal companion object {
        private const val RUNS_PAGE = 5
        private const val SHOWN = "alert.shown"
        private const val SEEN_RUN = "alert.seenRun:"
        private const val DEVICE = "device"
        /** The note of the session and the check for updates when the server refuses this protocol. */
        const val PROTOCOL_NOTE = "protocolUnsupported"
        private const val STUCK_SLICES = 3
        private val ONE_PER_JOB: Duration = Duration.ofDays(1)
        /** Ended by the user, the system or a change of the Job: none of them is a failure of the copy. */
        private val STOPPED = setOf("user_stopped", "inactive", "superseded", "plan_outdated", "device_relink_required")
    }
}

/** Whether the server refuses this version of the app; what was said to an older one is forgotten. */
internal fun StateTransaction.protocolRefused(appVersion: String): Boolean {
    val note = statusNotes().firstOrNull { it.key == AlertRules.PROTOCOL_NOTE } ?: return false
    val refused = try {
        JSONObject(note.json).optString("appVersion")
    } catch (_: JSONException) {
        ""
    }
    if (refused.isEmpty() || refused == appVersion) return true
    deleteStatusNote(note.key)
    return false
}

private typealias Shown = LinkedHashSet<Pair<AlertKind, String>>
