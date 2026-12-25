package app.devicecloud.backup.platform

import app.devicecloud.engine.platform.StateRetention
import android.database.Cursor
import android.database.sqlite.SQLiteDatabase
import app.devicecloud.engine.platform.AccessState
import app.devicecloud.engine.platform.AlertKind
import app.devicecloud.engine.platform.AlertState
import app.devicecloud.engine.platform.BaselineState
import app.devicecloud.engine.platform.BatchState
import app.devicecloud.engine.platform.IndexEntry
import app.devicecloud.engine.platform.IndexState
import app.devicecloud.engine.platform.JobCopy
import app.devicecloud.engine.platform.LastProbe
import app.devicecloud.engine.platform.LeaseKind
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.LocalRunBatch
import app.devicecloud.engine.platform.LocalRunEntry
import app.devicecloud.engine.platform.LocalRunIssue
import app.devicecloud.engine.platform.PendingPlanItem
import app.devicecloud.engine.platform.PendingUserRun
import app.devicecloud.engine.platform.PlanItemKind
import app.devicecloud.engine.platform.RootIdentity
import app.devicecloud.engine.platform.RunKind
import app.devicecloud.engine.platform.RunLease
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.Severity
import app.devicecloud.engine.platform.SourceState
import app.devicecloud.engine.platform.SourceStateKind
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.platform.StatusNote
import java.time.Duration
import java.time.Instant
import java.time.ZoneOffset
import java.time.format.DateTimeFormatter
import org.json.JSONObject

private val INSTANT = DateTimeFormatter.ofPattern("uuuu-MM-dd'T'HH:mm:ss.SSSSSSSSS'Z'").withZone(ZoneOffset.UTC)

/** The port over the tables of [STATE_MIGRATIONS], inside an open transaction of [db]. */
internal class SqliteStateTransaction(private val db: SQLiteDatabase) : StateTransaction {
    /** Whether something was written, which is what the mark of the base counts. */
    var wrote = false
        private set

    private fun write(sql: String, vararg args: Any?) {
        wrote = true
        db.execSQL(sql, args.map { it.toColumn() }.toTypedArray())
    }

    private fun put(table: String, vararg columns: Pair<String, Any?>) = write(
        "INSERT OR REPLACE INTO $table(${columns.joinToString { it.first }}) " +
            "VALUES (${columns.joinToString { "?" }})",
        *columns.map { it.second }.toTypedArray(),
    )

    private fun Any?.toColumn(): Any? = when (this) {
        is Instant -> INSTANT.format(this)
        is Duration -> toNanos()
        is Boolean -> if (this) 1 else 0
        is Enum<*> -> name
        else -> this
    }

    private fun <T> query(sql: String, vararg args: Any, row: Cursor.() -> T): List<T> =
        db.rawQuery(sql, args.map { it.toColumn().toString() }.toTypedArray()).use { cursor ->
            buildList { while (cursor.moveToNext()) add(cursor.row()) }
        }

    private fun Cursor.index(column: String) = getColumnIndexOrThrow(column)
    private fun Cursor.textOrNull(column: String): String? = index(column).let { if (isNull(it)) null else getString(it) }
    private fun Cursor.text(column: String): String = getString(index(column))
    private fun Cursor.long(column: String) = getLong(index(column))
    private fun Cursor.longOrNull(column: String) = index(column).let { if (isNull(it)) null else getLong(it) }
    private fun Cursor.flag(column: String) = long(column) != 0L
    private fun Cursor.instant(column: String): Instant = Instant.parse(text(column))
    private fun Cursor.instantOrNull(column: String) = textOrNull(column)?.let(Instant::parse)
    private inline fun <reified E : Enum<E>> Cursor.enum(column: String): E = enumValueOf<E>(text(column))

    override fun config(key: String) = keyValue("AgentConfig", key)

    override fun putConfig(key: String, value: String?) = putKeyValue("AgentConfig", key, value)

    override fun updateState(key: String) = keyValue("UpdateState", key)

    override fun putUpdateState(key: String, value: String?) = putKeyValue("UpdateState", key, value)

    private fun keyValue(table: String, key: String) =
        query("SELECT Value FROM $table WHERE Key = ?", key) { getString(0) }.firstOrNull()

    private fun putKeyValue(table: String, key: String, value: String?) =
        if (value == null) write("DELETE FROM $table WHERE Key = ?", key) else put(table, "Key" to key, "Value" to value)

    override fun jobs() = query("SELECT * FROM JobCopy ORDER BY rowid") {
        JobCopy(text("JobId"), long("Revision"), flag("Enabled"), text("Json"), instant("ReceivedAt"))
    }

    override fun replaceJobs(jobs: List<JobCopy>) {
        write("DELETE FROM JobCopy")
        jobs.forEach {
            put(
                "JobCopy", "JobId" to it.jobId, "Revision" to it.revision, "Enabled" to it.enabled,
                "Json" to it.json, "ReceivedAt" to it.receivedAt,
            )
        }
    }

    override fun sourceStates(jobId: String) =
        query("SELECT * FROM SourceState WHERE JobId = ? ORDER BY SourcePosition", jobId) {
            SourceState(
                jobId = text("JobId"),
                sourcePosition = long("SourcePosition").toInt(),
                sourceName = text("SourceName"),
                clientPath = text("ClientPath"),
                kind = enum<SourceStateKind>("Kind"),
                deviceRootNodeId = text("DeviceRootNodeId"),
                rootIdentity = textOrNull("RootIdentity")?.let(::identity),
                indexIdentity = textOrNull("IndexIdentity")?.let(::identity),
                baseline = enum<BaselineState>("Baseline"),
                accessState = enum<AccessState>("AccessState"),
                lastScanAt = instantOrNull("LastScanAt"),
                lastScanComplete = flag("LastScanComplete"),
                lastFullVerifyAt = instantOrNull("LastFullVerifyAt"),
                fullVerifyRequired = flag("FullVerifyRequired"),
                lastProbe = textOrNull("LastProbe")?.let { enumValueOf<LastProbe>(it) },
                indexGeneration = long("IndexGeneration"),
            )
        }

    override fun putSourceState(state: SourceState) = put(
        "SourceState",
        "JobId" to state.jobId,
        "SourceName" to state.sourceName,
        "SourcePosition" to state.sourcePosition,
        "ClientPath" to state.clientPath,
        "Kind" to state.kind,
        "DeviceRootNodeId" to state.deviceRootNodeId,
        "RootIdentity" to state.rootIdentity?.let(::json),
        "IndexIdentity" to state.indexIdentity?.let(::json),
        "Baseline" to state.baseline,
        "AccessState" to state.accessState,
        "LastScanAt" to state.lastScanAt,
        "LastScanComplete" to state.lastScanComplete,
        "LastFullVerifyAt" to state.lastFullVerifyAt,
        "FullVerifyRequired" to state.fullVerifyRequired,
        "LastProbe" to state.lastProbe,
        "IndexGeneration" to state.indexGeneration,
    )

    private fun json(identity: RootIdentity) = JSONObject()
        .put("root", identity.root)
        .put("volumes", JSONObject(identity.volumes))
        .toString()

    private fun identity(json: String): RootIdentity {
        val value = JSONObject(json)
        val volumes = value.getJSONObject("volumes")
        return RootIdentity(
            if (value.has("root")) value.getString("root") else null,
            volumes.keys().asSequence().associateWith { volumes.getString(it) },
        )
    }

    override fun deleteSource(jobId: String, sourceName: String) {
        write("DELETE FROM SourceState WHERE JobId = ? AND SourceName = ?", jobId, sourceName)
        write("DELETE FROM IndexEntry WHERE JobId = ? AND SourceName = ?", jobId, sourceName)
    }

    private fun Cursor.indexEntry() = IndexEntry(
        text("JobId"), text("SourceName"), text("RelativePath"), long("Size"), instant("MtimeUtc"),
        textOrNull("Sha256"), enum<IndexState>("State"), textOrNull("LastResult"), text("LastSeenScanId"),
        instantOrNull("ConfirmedAt"), instantOrNull("ChangeSeenAtUtc"),
    )

    override fun indexEntry(jobId: String, sourceName: String, relativePath: String) = query(
        "SELECT * FROM IndexEntry WHERE JobId = ? AND SourceName = ? AND RelativePath = ?",
        jobId, sourceName, relativePath,
    ) { indexEntry() }.firstOrNull()

    override fun indexEntries(jobId: String, sourceName: String, afterPath: String?, limit: Int) = query(
        "SELECT * FROM IndexEntry WHERE JobId = ? AND SourceName = ?" +
            (if (afterPath == null) "" else " AND RelativePath > ?") + " ORDER BY RelativePath LIMIT $limit",
        *listOfNotNull<Any>(jobId, sourceName, afterPath).toTypedArray(),
    ) { indexEntry() }

    override fun putIndexEntry(entry: IndexEntry) = put(
        "IndexEntry",
        "JobId" to entry.jobId,
        "SourceName" to entry.sourceName,
        "RelativePath" to entry.relativePath,
        "Size" to entry.size,
        "MtimeUtc" to entry.mtimeUtc,
        "Sha256" to entry.sha256,
        "State" to entry.state,
        "LastResult" to entry.lastResult,
        "LastSeenScanId" to entry.lastSeenScanId,
        "ConfirmedAt" to entry.confirmedAt,
        "ChangeSeenAtUtc" to entry.changeSeenAtUtc,
    )

    override fun deleteIndexEntry(jobId: String, sourceName: String, relativePath: String) = write(
        "DELETE FROM IndexEntry WHERE JobId = ? AND SourceName = ? AND RelativePath = ?",
        jobId, sourceName, relativePath,
    )

    private fun runsWhere(clause: String, vararg args: Any) = query("SELECT * FROM LocalRun $clause", *args) {
        LocalRun(
            text("Id"), text("JobId"), long("JobRevision"), textOrNull("ServerRunId"), text("Trigger"),
            enum<RunKind>("Kind"), enum<RunPhase>("Phase"), text("ScanId"), instant("StartedAt"),
            instantOrNull("FinishedAt"), textOrNull("EndReason"), textOrNull("StatsJson"),
        )
    }

    override fun run(id: String) = runsWhere("WHERE Id = ?", id).firstOrNull()

    override fun runs(jobId: String) = runsWhere("WHERE JobId = ? ORDER BY StartedAt DESC", jobId)

    override fun runs(jobId: String, offset: Int, limit: Int) =
        runsWhere("WHERE JobId = ? ORDER BY StartedAt DESC LIMIT ? OFFSET ?", jobId, limit, offset)

    override fun lastRunStart(jobId: String, notAfter: Instant?): Instant? {
        val upTo = if (notAfter == null) "" else " AND StartedAt <= ?"
        val args = listOfNotNull<Any>(jobId, notAfter)
        return query(
            "SELECT StartedAt FROM LocalRun WHERE JobId = ?$upTo ORDER BY StartedAt DESC LIMIT 1",
            *args.toTypedArray(),
        ) { instant("StartedAt") }.firstOrNull()
    }

    override fun prune(listedJobIds: Set<String>, now: Instant) {
        val finished = RunPhase.entries.filter { it.isFinal }.joinToString { "'${it.name}'" }
        listOf("LocalRunEntry", "LocalRunBatch").forEach {
            write("DELETE FROM $it WHERE LocalRunId IN (SELECT Id FROM LocalRun WHERE Phase IN ($finished))")
        }
        // Without window functions: the SQLite of API 29 has none. Neither query reads what a run says.
        // In the text: a bound argument arrives as TEXT, which a count is never greater than.
        val crowded = query("SELECT JobId FROM LocalRun GROUP BY JobId HAVING COUNT(*) > ${StateRetention.RUNS_PER_JOB}") { text("JobId") }
        crowded.forEach { jobId ->
            query(
                "SELECT Id, Phase FROM LocalRun WHERE JobId = ? ORDER BY StartedAt DESC, rowid DESC " +
                    "LIMIT -1 OFFSET ${StateRetention.RUNS_PER_JOB}",
                jobId,
            ) { text("Id") to enum<RunPhase>("Phase") }
                .filter { (_, phase) -> phase.isFinal }
                .forEach { (id, _) -> deleteRun(id) }
        }
        forgetAbsentJobs(listedJobIds, now)
    }

    private fun forgetAbsentJobs(listed: Set<String>, now: Instant) {
        listed.forEach { putConfig(StateRetention.ABSENT_SINCE + it, null) }
        // IndexEntry is large and its key starts with the Job: it is walked from one Job to the next, not read whole.
        val withState = query(
            "WITH RECURSIVE Indexed(Id) AS (SELECT MIN(JobId) FROM IndexEntry UNION ALL " +
                "SELECT (SELECT MIN(JobId) FROM IndexEntry WHERE JobId > Indexed.Id) FROM Indexed WHERE Id IS NOT NULL) " +
                "SELECT Id AS JobId FROM Indexed WHERE Id IS NOT NULL UNION SELECT JobId FROM SourceState " +
                "UNION SELECT JobId FROM LocalRun UNION SELECT JobId FROM LocalPendingPlan",
        ) { text("JobId") }
        val unfinished = unfinishedRuns().mapTo(HashSet()) { it.jobId }
        (withState - listed).forEach { jobId ->
            val key = StateRetention.ABSENT_SINCE + jobId
            val since = config(key)?.let(Instant::parse)
            if (since == null) {
                putConfig(key, now.toString())
            } else if (jobId !in unfinished && Duration.between(since, now) >= StateRetention.AGE) {
                deleteJobData(jobId)
                putConfig(key, null)
            }
        }
    }

    override fun unfinishedRuns(): List<LocalRun> {
        val open = RunPhase.entries.filterNot { it.isFinal }.joinToString { "'${it.name}'" }
        return runsWhere("WHERE Phase IN ($open) ORDER BY StartedAt")
    }

    override fun putRun(run: LocalRun) = put(
        "LocalRun",
        "Id" to run.id,
        "JobId" to run.jobId,
        "JobRevision" to run.jobRevision,
        "ServerRunId" to run.serverRunId,
        "\"Trigger\"" to run.trigger,
        "Kind" to run.kind,
        "Phase" to run.phase,
        "ScanId" to run.scanId,
        "StartedAt" to run.startedAt,
        "FinishedAt" to run.finishedAt,
        "EndReason" to run.endReason,
        "StatsJson" to run.statsJson,
    )

    override fun deleteRun(id: String) {
        write("DELETE FROM LocalRun WHERE Id = ?", id)
        listOf("LocalRunBatch", "LocalRunEntry", "LocalRunIssue").forEach {
            write("DELETE FROM $it WHERE LocalRunId = ?", id)
        }
    }

    override fun runBatches(localRunId: String) =
        query("SELECT * FROM LocalRunBatch WHERE LocalRunId = ? ORDER BY Seq", localRunId) {
            LocalRunBatch(
                text("LocalRunId"), long("Seq"), text("BatchId"), long("EntryCount").toInt(),
                long("DeletionCount").toInt(), enum<BatchState>("State"),
            )
        }

    override fun putRunBatch(batch: LocalRunBatch) = put(
        "LocalRunBatch",
        "LocalRunId" to batch.localRunId,
        "Seq" to batch.seq,
        "BatchId" to batch.batchId,
        "EntryCount" to batch.entryCount,
        "DeletionCount" to batch.deletionCount,
        "State" to batch.state,
    )

    override fun runEntries(localRunId: String, afterSeq: Long?, limit: Int) = query(
        "SELECT * FROM LocalRunEntry WHERE LocalRunId = ?" +
            (if (afterSeq == null) "" else " AND Seq > ?") + " ORDER BY Seq LIMIT $limit",
        *listOfNotNull<Any>(localRunId, afterSeq).toTypedArray(),
    ) {
        LocalRunEntry(
            text("LocalRunId"), long("Seq"), text("SourceName"), text("RelativePath"), enum<PlanItemKind>("Kind"),
            longOrNull("Size"), instantOrNull("MtimeUtc"), textOrNull("Sha256"), textOrNull("EntryId"),
            textOrNull("Result"), textOrNull("UploadId"), textOrNull("TusLocation"), long("Attempts").toInt(),
            instantOrNull("SourceMtimeUtc"), instantOrNull("ChangeSeenAtUtc"),
        )
    }

    override fun putRunEntry(entry: LocalRunEntry) = put(
        "LocalRunEntry",
        "LocalRunId" to entry.localRunId,
        "Seq" to entry.seq,
        "SourceName" to entry.sourceName,
        "RelativePath" to entry.relativePath,
        "Kind" to entry.kind,
        "Size" to entry.size,
        "MtimeUtc" to entry.mtimeUtc,
        "Sha256" to entry.sha256,
        "EntryId" to entry.entryId,
        "Result" to entry.result,
        "UploadId" to entry.uploadId,
        "TusLocation" to entry.tusLocation,
        "Attempts" to entry.attempts,
        "SourceMtimeUtc" to entry.sourceMtimeUtc,
        "ChangeSeenAtUtc" to entry.changeSeenAtUtc,
    )

    override fun runIssues(localRunId: String) =
        query("SELECT * FROM LocalRunIssue WHERE LocalRunId = ? ORDER BY Seq", localRunId) {
            LocalRunIssue(
                text("LocalRunId"), long("Seq"), text("SourceName"), textOrNull("RelativePath"), text("Code"),
            )
        }

    override fun deleteRunIssues(localRunId: String) {
        db.delete("LocalRunIssue", "LocalRunId = ?", arrayOf(localRunId))
    }

    override fun putRunIssue(issue: LocalRunIssue) = put(
        "LocalRunIssue",
        "LocalRunId" to issue.localRunId,
        "Seq" to issue.seq,
        "SourceName" to issue.sourceName,
        "RelativePath" to issue.relativePath,
        "Code" to issue.code,
    )

    override fun pendingPlan(jobId: String, afterSeq: Long?, limit: Int) = query(
        "SELECT * FROM LocalPendingPlan WHERE JobId = ?" +
            (if (afterSeq == null) "" else " AND Seq > ?") + " ORDER BY Seq LIMIT $limit",
        *listOfNotNull<Any>(jobId, afterSeq).toTypedArray(),
    ) {
        PendingPlanItem(
            text("JobId"), long("Seq"), text("SourceName"), text("RelativePath"), enum<PlanItemKind>("Kind"),
            longOrNull("Size"), instantOrNull("MtimeUtc"), textOrNull("Sha256"),
            instantOrNull("SourceMtimeUtc"), instantOrNull("ChangeSeenAtUtc"),
        )
    }

    override fun putPendingPlanItem(item: PendingPlanItem) = put(
        "LocalPendingPlan",
        "JobId" to item.jobId,
        "Seq" to item.seq,
        "SourceName" to item.sourceName,
        "RelativePath" to item.relativePath,
        "Kind" to item.kind,
        "Size" to item.size,
        "MtimeUtc" to item.mtimeUtc,
        "Sha256" to item.sha256,
        "SourceMtimeUtc" to item.sourceMtimeUtc,
        "ChangeSeenAtUtc" to item.changeSeenAtUtc,
    )

    override fun deletePendingPlan(jobId: String) = write("DELETE FROM LocalPendingPlan WHERE JobId = ?", jobId)

    override fun runLease() = query("SELECT * FROM RunLease") {
        RunLease(
            text("OwnerId"), text("OwnerBootId"), enum<LeaseKind>("Kind"), instant("AcquiredAt"),
            instant("HeartbeatAt"), Duration.ofNanos(long("HeartbeatElapsedNanos")),
        )
    }.firstOrNull()

    override fun putRunLease(lease: RunLease?) {
        if (lease == null) return write("DELETE FROM RunLease")
        put(
            "RunLease",
            "Id" to 1,
            "OwnerId" to lease.ownerId,
            "OwnerBootId" to lease.ownerBootId,
            "Kind" to lease.kind,
            "AcquiredAt" to lease.acquiredAt,
            "HeartbeatAt" to lease.heartbeatAt,
            "HeartbeatElapsedNanos" to lease.heartbeatElapsed,
        )
    }

    override fun pendingUserRuns() = query("SELECT * FROM PendingUserRun ORDER BY RequestedAt") {
        PendingUserRun(text("JobId"), instant("RequestedAt"))
    }

    override fun putPendingUserRun(run: PendingUserRun) =
        put("PendingUserRun", "JobId" to run.jobId, "RequestedAt" to run.requestedAt)

    override fun deletePendingUserRun(jobId: String) = write("DELETE FROM PendingUserRun WHERE JobId = ?", jobId)

    override fun alertState(kind: AlertKind, key: String) =
        query("SELECT LastShownAt FROM AlertState WHERE Kind = ? AND Key = ?", kind, key) {
            AlertState(kind, key, instant("LastShownAt"))
        }.firstOrNull()

    override fun putAlertState(state: AlertState) =
        put("AlertState", "Kind" to state.kind, "Key" to state.key, "LastShownAt" to state.lastShownAt)

    override fun deleteAlertState(kind: AlertKind, key: String) =
        write("DELETE FROM AlertState WHERE Kind = ? AND Key = ?", kind, key)

    override fun statusNotes() = query("SELECT * FROM StatusNote ORDER BY rowid") {
        StatusNote(text("Key"), enum<Severity>("Severity"), text("Json"), instant("At"))
    }

    override fun putStatusNote(note: StatusNote) =
        put("StatusNote", "Key" to note.key, "Severity" to note.severity, "Json" to note.json, "At" to note.at)

    override fun deleteStatusNote(key: String) = write("DELETE FROM StatusNote WHERE Key = ?", key)

    override fun deleteJobData(jobId: String) {
        runs(jobId).forEach { deleteRun(it.id) }
        listOf("JobCopy", "SourceState", "IndexEntry", "LocalPendingPlan", "PendingUserRun").forEach {
            write("DELETE FROM $it WHERE JobId = ?", jobId)
        }
    }

    override fun deleteBackupData() {
        listOf(
            "JobCopy", "SourceState", "IndexEntry", "LocalRun", "LocalRunBatch", "LocalRunEntry", "LocalRunIssue",
            "LocalPendingPlan", "PendingUserRun", "AlertState", "StatusNote",
        ).forEach { write("DELETE FROM $it") }
    }

    override fun deleteAll() {
        listOf(
            "AgentConfig", "JobCopy", "SourceState", "IndexEntry", "LocalRun", "LocalRunBatch", "LocalRunEntry",
            "LocalRunIssue", "LocalPendingPlan", "PendingUserRun", "AlertState", "UpdateState", "StatusNote",
        ).forEach { write("DELETE FROM $it") }
    }
}
