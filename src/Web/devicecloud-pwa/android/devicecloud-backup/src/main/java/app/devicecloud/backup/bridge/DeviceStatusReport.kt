package app.devicecloud.backup.bridge

import android.content.Context
import app.devicecloud.backup.platform.AndroidMediaPlatform
import app.devicecloud.backup.platform.MediaAccess
import app.devicecloud.backup.platform.PathAccess
import app.devicecloud.engine.platform.DeviceConditions
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.SourceState
import app.devicecloud.engine.platform.StatusNote
import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.ProtocolException
import app.devicecloud.engine.protocol.v1.ScheduleKind
import app.devicecloud.engine.schedule.CronSchedule
import app.devicecloud.engine.schedule.Scheduler
import app.devicecloud.engine.session.CredentialNotLoaded
import app.devicecloud.engine.session.SessionState
import com.getcapacitor.JSArray
import com.getcapacitor.JSObject
import java.time.Duration
import java.time.Instant
import java.time.ZoneId
import org.json.JSONException
import org.json.JSONObject

/** What a source lacks to be read (app-android.md §4.3). */
fun interface SourceAccess {
    fun missing(clientPath: String): List<String>
}

class AndroidSourceAccess(private val context: Context) : SourceAccess {
    override fun missing(clientPath: String): List<String> = when {
        clientPath == MEDIA_LIBRARY -> media()
        clientPath.startsWith("/") -> if (PathAccess(context).canRead()) emptyList() else listOf("all_files")
        clientPath.startsWith("content://") -> if (granted(clientPath)) emptyList() else listOf("folder_access")
        else -> emptyList()
    }

    private fun media(): List<String> {
        val platform = AndroidMediaPlatform(context)
        return listOfNotNull(
            when (platform.access()) {
                MediaAccess.Full -> null
                MediaAccess.Partial -> "media_partial"
                MediaAccess.Denied -> "media"
            },
            // Without it the originals keep no location, and the gallery is not copied at all (§4.3).
            "media_location".takeIf { !platform.originalsReadable() },
        )
    }

    /** A grant of a tree also covers what is under it. */
    private fun granted(uri: String) = context.contentResolver.persistedUriPermissions.any {
        val tree = it.uri.toString()
        it.isReadPermission && (uri == tree || uri.startsWith("$tree/"))
    }

    companion object {
        /** The `clientPath` of the media library of the phone (§4.3). */
        const val MEDIA_LIBRARY = "content://media/external/file"
    }
}

/** The answer of `getDeviceStatus`: built field by field, so that nothing else can leave. */
class DeviceStatusReport(
    private val sessions: suspend () -> ServerSession?,
    private val store: EngineStateStore,
    private val access: SourceAccess,
    private val conditions: DeviceConditions,
    private val notificationsAllowed: () -> Boolean,
    private val clock: EngineClock,
) {
    private class Stored(val job: AgentJob, val runs: List<LocalRun>, val sources: List<SourceState>, val since: Instant)

    suspend fun read(): JSObject {
        val status = JSObject()
        val session = sessions()?.session
        if (session == null) {
            status.put("credentialState", SessionState.None.wire())
        } else {
            try {
                val current = session.status()
                status.put("credentialState", current.state.wire())
                current.account?.let { account ->
                    status.put("deviceId", account.deviceId)
                    status.put("deviceName", store.transaction { config(DeviceLinker.DEVICE_NAME) })
                    status.put("ownerUserName", account.ownerUserName)
                    status.put("ownerDisplayName", account.ownerDisplayName)
                }
            } catch (_: CredentialNotLoaded) {
                // Unknown just now: the field is left out rather than guessed.
            }
        }
        val (jobs, notes) = store.transaction {
            val jobs = jobs().mapNotNull { copy ->
                val job = parse(copy.json) ?: return@mapNotNull null
                val registered = config(REGISTERED + job.id)?.let { runCatching { Instant.parse(it) }.getOrNull() }
                Stored(job, runs(job.id, 0, 1), sourceStates(job.id), registered ?: copy.receivedAt)
            }
            jobs to statusNotes()
        }
        return status
            .put("jobs", JSArray(jobs.map(::job)))
            .put("notices", JSArray(notes.map(::notice)))
            .put(
                "battery",
                JSObject()
                    .put("optimizationExempt", conditions.batteryOptimizationExempt())
                    .put("powerSaveOrIdle", conditions.powerSaveOrIdle()),
            )
            .put("notificationsAllowed", notificationsAllowed())
    }

    private fun parse(json: String): AgentJob? = try {
        AgentJob.fromJson(JSONObject(json))
    } catch (_: JSONException) {
        null
    } catch (_: ProtocolException) {
        null
    }

    private fun job(stored: Stored): JSObject {
        val job = stored.job
        val json = JSObject().put("jobId", job.id).put("name", job.name).put("enabled", job.enabled)
        json.put("nextRunAt", nextRun(stored)?.toString())
        stored.runs.maxByOrNull { it.startedAt }?.let { run ->
            json.put(
                "lastRun",
                JSObject()
                    .put("startedAt", run.startedAt.toString())
                    .put("finishedAt", run.finishedAt?.toString())
                    .put("phase", run.phase.name.lowercase())
                    .put("endReason", run.endReason),
            )
        }
        val sources = job.sources.mapIndexed { position, source ->
            val candidates = stored.sources.filter { it.clientPath == source.clientPath }
            val state = candidates.firstOrNull { it.sourcePosition == position }
                ?: candidates.firstOrNull { it.sourceName == source.name }
            // The path stays here: the page knows the sources by their name.
            JSObject()
                .put("name", source.name)
                .put("kind", state?.kind?.name?.camel())
                .put("probe", state?.lastProbe?.name?.camel())
                .put("access", state?.accessState?.name?.camel())
                .put("missingPermissions", JSArray(access.missing(source.clientPath)))
        }
        return json.put("sources", JSArray(sources))
    }

    /** The pauta of the scheduler (§7.1), without its waits nor the conditions of the phone. */
    private fun nextRun(stored: Stored): Instant? {
        val job = stored.job
        if (!job.enabled) return null
        val now = clock.wallNow()
        if (job.runRequested) return now
        val anchor = stored.runs.maxOfOrNull { it.startedAt } ?: stored.since
        val earliest = anchor + Scheduler.MIN_PERIOD
        val schedule = job.schedule
        val next = when (schedule.kind) {
            ScheduleKind.INTERVAL -> schedule.intervalMinutes?.takeIf { it > 0 }
                ?.let { maxOf(anchor + Duration.ofMinutes(it.toLong()), earliest) }
            ScheduleKind.CRON -> {
                val zone = runCatching { ZoneId.of(schedule.timeZone) }.getOrNull() ?: return null
                CronSchedule.parse(schedule.cron)?.nextAfter(anchor, zone)?.let { maxOf(it, earliest) }
            }
        } ?: return null
        return maxOf(next, now)
    }

    /** Of the detail of a note only what the page says is passed on: how much does not fit, if it is known. */
    private fun notice(note: StatusNote): JSObject {
        val notice = JSObject()
            .put("key", note.key)
            .put("severity", note.severity.name.lowercase())
            .put("at", note.at.toString())
        val missing = runCatching { JSONObject(note.json).optLong("missingBytes") }.getOrDefault(0)
        if (missing > 0) notice.put("missingBytes", missing)
        return notice
    }

    private fun String.camel() = replaceFirstChar { it.lowercase() }

    private companion object {
        /** Where the scheduler notes when it first saw a Job. */
        const val REGISTERED = "scheduler.registeredAt:"
    }
}
