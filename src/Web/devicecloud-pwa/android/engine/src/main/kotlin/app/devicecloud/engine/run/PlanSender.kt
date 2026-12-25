package app.devicecloud.engine.run

import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.gate.RunPermit
import app.devicecloud.engine.platform.AccessState
import app.devicecloud.engine.platform.BatchState
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.IndexEntry
import app.devicecloud.engine.platform.IndexState
import app.devicecloud.engine.platform.LastProbe
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.LocalRunBatch
import app.devicecloud.engine.platform.LocalRunEntry
import app.devicecloud.engine.platform.PlanItemKind
import app.devicecloud.engine.platform.RunKind
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.Severity
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.SourceState
import app.devicecloud.engine.platform.SourceStateKind
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.platform.StatusNote
import app.devicecloud.engine.platform.StopSignal
import app.devicecloud.engine.platform.isStopped
import app.devicecloud.engine.protocol.BackupProtocolClient
import app.devicecloud.engine.protocol.ClosePlanOutcome
import app.devicecloud.engine.protocol.ProtocolFailure
import app.devicecloud.engine.protocol.failure
import app.devicecloud.engine.protocol.interruptibleBy
import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.AgentJobSource
import app.devicecloud.engine.protocol.v1.ClosePlanRequest
import app.devicecloud.engine.protocol.v1.ContentHash
import app.devicecloud.engine.protocol.v1.DeletionEntryResults
import app.devicecloud.engine.protocol.v1.FileEntryResults
import app.devicecloud.engine.protocol.v1.ManifestBatchRequest
import app.devicecloud.engine.protocol.v1.ManifestBatchResponse
import app.devicecloud.engine.protocol.v1.ManifestDeletionEntry
import app.devicecloud.engine.protocol.v1.ManifestFileEntry
import app.devicecloud.engine.protocol.v1.ProtocolException
import app.devicecloud.engine.protocol.v1.ProtocolLimits
import app.devicecloud.engine.schedule.forgetStop
import app.devicecloud.engine.scan.DeletionDetector
import app.devicecloud.engine.scan.ScanSettings
import app.devicecloud.engine.scan.reportEmptyFolders
import java.time.Instant
import kotlin.time.Duration
import kotlin.time.Duration.Companion.seconds
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONObject

/** Sends a saved plan by batches, closes it and records what the server confirmed. */
internal class PlanSender(
    private val protocol: BackupProtocolClient,
    private val gate: RunGate,
    private val detector: DeletionDetector,
    private val clock: EngineClock,
    private val stop: StopSignal,
    private val readers: (AgentJobSource) -> SourceReader,
    private val settings: ScanSettings,
    private val newId: () -> String,
    private val pause: suspend (Duration) -> Unit,
) {
    /** @return null when the plan no longer holds and the run has to be given up. */
    suspend fun send(run: LocalRun, job: AgentJob, limits: ProtocolLimits, permit: RunPermit): PlanOutcome? {
        var current = run
        var renamedBatch = false
        var incomplete = 0
        var wait = 1
        while (true) {
            if (stop.isStopped) return PlanOutcome.Stopped
            val runId = current.serverRunId!!
            try {
                if (current.phase == RunPhase.Planning) {
                    when (sendBatches(current, job, limits, permit)) {
                        Batches.Sent -> current = move(current, RunPhase.Closing, permit)
                        Batches.Stopped -> return PlanOutcome.Stopped
                        Batches.Outdated -> return null
                    }
                }
                val batches = gate.transaction(permit) { runBatches(current.id) }
                    .filter { it.entryCount + it.deletionCount > 0 }
                val request = ClosePlanRequest(
                    batches.size,
                    batches.sumOf { it.entryCount },
                    batches.sumOf { it.deletionCount },
                )
                when (val answer = call { closePlan(runId, request) }) {
                    is ClosePlanOutcome.Linking -> {
                        pause(wait.seconds)
                        wait = minOf(wait + 1, MAX_WAIT_SECONDS)
                    }
                    is ClosePlanOutcome.Incomplete -> {
                        if (++incomplete >= INCOMPLETE_ATTEMPTS) return null
                        gate.transaction(permit) {
                            runBatches(current.id).filter { it.entryCount + it.deletionCount > 0 }
                                .forEach { putRunBatch(it.copy(state = BatchState.Pending)) }
                        }
                        current = move(current, RunPhase.Planning, permit)
                    }
                    is ClosePlanOutcome.QuotaExceeded ->
                        return quotaExceeded(current, answer.scopes.maxOfOrNull { it.missingBytes } ?: 0, permit)
                    is ClosePlanOutcome.Uploading -> {
                        val waiting = answer.deletions?.pendingConfirmation ?: 0
                        return PlanOutcome.ReadyToUpload(confirm(current, waiting, permit))
                    }
                }
            } catch (e: ProtocolException) {
                when {
                    e.failure == ProtocolFailure.BATCH_ID_REUSED && !renamedBatch -> {
                        renamedBatch = true
                        gate.transaction(permit) {
                            runBatches(current.id).firstOrNull { it.state == BatchState.Pending }
                                ?.let { putRunBatch(it.copy(batchId = newId())) }
                        }
                    }
                    e.failure == ProtocolFailure.PLAN_CLOSED && current.phase == RunPhase.Planning -> {
                        gate.transaction(permit) { withdrawUnaccepted(current) }
                        current = move(current, RunPhase.Closing, permit)
                    }
                    e.failure in REPLAN -> return null
                    else -> throw e
                }
            }
        }
    }

    private enum class Batches { Sent, Stopped, Outdated }

    /** The saved batches take the entries in order; the pending ones are sent again, and new ones follow. */
    private suspend fun sendBatches(run: LocalRun, job: AgentJob, limits: ProtocolLimits, permit: RunPermit): Batches {
        val saved = gate.transaction(permit) { runBatches(run.id) }
        var cursor: Long? = null
        for (batch in saved) {
            val count = batch.entryCount + batch.deletionCount
            val entries = gate.transaction(permit) { nextEntries(run.id, cursor, count) }
            cursor = entries.lastOrNull()?.seq ?: cursor
            if (batch.state == BatchState.Accepted) continue
            if (stop.isStopped) return Batches.Stopped
            // The same id has to carry the same content: a deletion that reappeared breaks that.
            if (stillDeleted(job, entries, permit).size != entries.size) return Batches.Outdated
            submit(run, batch, entries, permit)
        }
        var seq = (saved.maxOfOrNull { it.seq } ?: -1) + 1
        val maxEntries = limits.batchMaxEntries.coerceIn(1, MAX_BATCH_ENTRIES)
        while (true) {
            if (stop.isStopped) return Batches.Stopped
            var bytes = ENVELOPE_BYTES
            val taken = gate.transaction(permit) { nextEntries(run.id, cursor, maxEntries) }
                .withIndex()
                .takeWhile { (index, entry) ->
                    bytes += entry.wireSize() + 1
                    index == 0 || bytes <= limits.batchMaxBytes
                }
                .map { it.value }
            if (taken.isEmpty()) return Batches.Sent
            cursor = taken.last().seq
            val entries = stillDeleted(job, taken, permit)
            val kept = entries.map { it.seq }.toSet()
            val batch = LocalRunBatch(
                localRunId = run.id,
                seq = seq,
                batchId = newId(),
                entryCount = entries.count { it.kind == PlanItemKind.File },
                deletionCount = entries.count { it.kind == PlanItemKind.Deletion },
                state = BatchState.Pending,
            )
            gate.transaction(permit) {
                taken.filter { it.seq !in kept }.forEach { putRunEntry(it.copy(result = WITHDRAWN)) }
                if (entries.isNotEmpty()) putRunBatch(batch)
            }
            if (entries.isEmpty()) continue
            seq++
            submit(run, batch, entries, permit)
        }
    }

    /** The plan closed without them: they are not part of it, so nothing is uploaded or confirmed (§6.5). */
    private fun StateTransaction.withdrawUnaccepted(run: LocalRun) {
        eachEntry(run.id) { if (it.result == null) putRunEntry(it.copy(result = WITHDRAWN)) }
        runBatches(run.id).filter { it.state == BatchState.Pending }
            .forEach { putRunBatch(it.copy(entryCount = 0, deletionCount = 0, state = BatchState.Accepted)) }
    }

    private fun StateTransaction.nextEntries(runId: String, afterSeq: Long?, count: Int): List<LocalRunEntry> {
        val found = mutableListOf<LocalRunEntry>()
        var after = afterSeq
        while (found.size < count) {
            val page = runEntries(runId, after, settings.batchSize)
            page.asSequence().filter { it.result != WITHDRAWN }.take(count - found.size).forEach(found::add)
            if (page.size < settings.batchSize) break
            after = page.last().seq
        }
        return found
    }

    /** The entries without the deletions that are not certainly missing right now. */
    private suspend fun stillDeleted(job: AgentJob, entries: List<LocalRunEntry>, permit: RunPermit): List<LocalRunEntry> {
        val runId = entries.firstOrNull()?.localRunId ?: return entries
        val gone = entries.filter { it.kind == PlanItemKind.Deletion }.groupBy { it.sourceName }
            .flatMap { (name, deletions) ->
                val source = job.sources.firstOrNull { it.name == name } ?: return@flatMap emptyList()
                val paths = deletions.map { it.relativePath }
                val check = detector.stillMissing(job, source, readers(source), paths, permit)
                gate.transaction(permit) { reportEmptyFolders(runId, name, check.emptyFolders) }
                check.paths.map { name to it }
            }
            .toSet()
        return entries.filter { it.kind == PlanItemKind.File || (it.sourceName to it.relativePath) in gone }
    }

    private suspend fun submit(run: LocalRun, batch: LocalRunBatch, entries: List<LocalRunEntry>, permit: RunPermit) {
        val (files, deletions) = entries.partition { it.kind == PlanItemKind.File }
        val request = ManifestBatchRequest(batch.batchId, files.map { it.file() }, deletions.map { it.deletion() })
        val response = call { submitBatch(run.serverRunId!!, request) }
        // Exactly one result per entry of this batch, or it is not known what the server took.
        if (response.batchId != batch.batchId ||
            response.entries.map { it.index }.sorted() != files.indices.toList() ||
            response.deletions.map { it.index }.sorted() != deletions.indices.toList()
        ) {
            throw ProtocolException(null, null, detail = "The answer does not match the batch.")
        }
        gate.transaction(permit) {
            record(run, files, deletions, response)
            putRunBatch(batch.copy(state = BatchState.Accepted))
        }
    }

    private fun StateTransaction.record(
        run: LocalRun,
        files: List<LocalRunEntry>,
        deletions: List<LocalRunEntry>,
        response: ManifestBatchResponse,
    ) {
        response.entries.forEach { answer ->
            val entry = files.getOrNull(answer.index) ?: return@forEach
            putRunEntry(entry.copy(entryId = answer.entryId, result = answer.result, uploadId = answer.uploadId))
            val known = indexEntry(run.jobId, entry.sourceName, entry.relativePath)
            when (answer.result) {
                FileEntryResults.UNCHANGED ->
                    putIndexEntry(entry.index(run, IndexState.Confirmed, answer.result))
                FileEntryResults.LINK ->
                    putIndexEntry(entry.index(run, IndexState.Pending, "link_pending"))
                // Nothing else is confirmed: what was, is not any more.
                else -> if (known?.state == IndexState.Confirmed) {
                    putIndexEntry(known.copy(state = IndexState.Pending, lastResult = answer.result, confirmedAt = null))
                }
            }
        }
        response.deletions.forEach { answer ->
            val entry = deletions.getOrNull(answer.index) ?: return@forEach
            putRunEntry(entry.copy(entryId = answer.entryId, result = answer.result))
            if (answer.result == DeletionEntryResults.IGNORED_CONFLICTS_WITH_FILE) {
                deleteIndexEntry(run.jobId, entry.sourceName, entry.relativePath)
            }
        }
    }

    private suspend fun quotaExceeded(run: LocalRun, missingBytes: Long, permit: RunPermit): PlanOutcome {
        val now = clock.wallNow()
        val ended = run.copy(phase = RunPhase.Failed, finishedAt = now, endReason = QUOTA_EXCEEDED)
        gate.transaction(permit) {
            putStatusNote(quotaNote(run.jobId, missingBytes, now))
            deletePendingPlan(run.jobId)
            forgetStop(run.jobId)
            putRun(ended)
        }
        return PlanOutcome.Ended(ended)
    }

    /** The plan is closed on the server: deletions are reported and the run goes on to the uploads. */
    private suspend fun confirm(run: LocalRun, pendingDeletions: Int, permit: RunPermit): LocalRun {
        val links = HashSet<String>()
        gate.transaction(permit) {
            eachEntry(run.id) { if (it.result == FileEntryResults.LINK) it.entryId?.let(links::add) }
        }
        // A link the server could not make is now an upload.
        val converted = if (links.isEmpty()) {
            emptyMap()
        } else {
            call { listPendingUploads(run.serverRunId!!).filter { it.entryId in links }.associate { it.entryId to it.uploadId } }
        }
        val uploading = run.copy(
            phase = RunPhase.Uploading,
            statsJson = JSONObject(run.statsJson ?: "{}").put(PENDING_DELETIONS, pendingDeletions).toString(),
        )
        gate.transaction(permit) {
            var accepted = false
            eachEntry(run.id) { entry ->
                if (entry.result != null && entry.result != FileEntryResults.ERROR && entry.result != WITHDRAWN) {
                    accepted = true
                }
                if (entry.kind == PlanItemKind.Deletion && entry.result == DeletionEntryResults.ACCEPTED) {
                    indexEntry(run.jobId, entry.sourceName, entry.relativePath)?.let {
                        putIndexEntry(it.copy(state = IndexState.DeletionReported, confirmedAt = null))
                    }
                }
                converted[entry.entryId]?.let {
                    putRunEntry(entry.copy(result = FileEntryResults.UPLOAD, uploadId = it))
                }
            }
            if (pendingPlan(run.jobId, null, 1).isNotEmpty()) {
                // A continuation that got nothing through must not open another one for ever.
                if (run.kind == RunKind.Continuation && !accepted) deletePendingPlan(run.jobId)
            } else {
                reconciled(run.jobId)
            }
            deleteStatusNote("$QUOTA_EXCEEDED:${run.jobId}")
            putRun(uploading)
        }
        return uploading
    }

    private fun StateTransaction.reconciled(jobId: String) {
        sourceStates(jobId)
            .filter { it.fullVerifyRequired && it.wasRead() }
            .forEach { putSourceState(it.copy(lastFullVerifyAt = clock.wallNow(), fullVerifyRequired = false)) }
    }

    /**
     * The source was read, even if not all of it: what was not read is not confirmed by this. An emptied MediaStore
     * volume leaves the others read.
     */
    private fun SourceState.wasRead() = accessState != AccessState.Lost &&
        (lastProbe == LastProbe.Ok || lastProbe == LastProbe.Changed ||
            (lastProbe == LastProbe.SuspiciousEmpty && kind == SourceStateKind.MediaStore))

    private fun StateTransaction.eachEntry(runId: String, block: (LocalRunEntry) -> Unit) {
        var after: Long? = null
        do {
            val page = runEntries(runId, after, settings.batchSize)
            page.forEach(block)
            after = page.lastOrNull()?.seq
        } while (page.size >= settings.batchSize)
    }

    private fun LocalRunEntry.file() = ManifestFileEntry(
        sourceName,
        relativePath,
        size!!,
        mtimeUtc!!,
        ContentHash.parse(ContentHash.PREFIX + sha256!!),
    )

    private fun LocalRunEntry.deletion() = ManifestDeletionEntry(sourceName, relativePath)

    private fun LocalRunEntry.wireSize(): Int =
        (if (kind == PlanItemKind.File) file().toJson() else deletion().toJson()).toString().toByteArray().size

    private fun LocalRunEntry.index(run: LocalRun, state: IndexState, lastResult: String) = IndexEntry(
        jobId = run.jobId,
        sourceName = sourceName,
        relativePath = relativePath,
        size = size!!,
        mtimeUtc = sourceMtimeUtc ?: mtimeUtc!!,
        sha256 = sha256,
        state = state,
        lastResult = lastResult,
        lastSeenScanId = run.scanId,
        confirmedAt = clock.wallNow().takeIf { state == IndexState.Confirmed },
        changeSeenAtUtc = changeSeenAtUtc,
    )

    private suspend fun move(run: LocalRun, phase: RunPhase, permit: RunPermit): LocalRun {
        val moved = run.copy(phase = phase)
        gate.transaction(permit) { putRun(moved) }
        return moved
    }

    private suspend fun <T> call(block: BackupProtocolClient.() -> T): T =
        withContext(Dispatchers.IO) { interruptibleBy(stop) { protocol.block() } }

    private companion object {
        val REPLAN = setOf(
            ProtocolFailure.BATCH_TOO_LARGE,
            ProtocolFailure.PLAN_TOO_LARGE,
            ProtocolFailure.INVALID_BATCH,
        )
        const val MAX_BATCH_ENTRIES = 1000
        const val INCOMPLETE_ATTEMPTS = 3
        const val MAX_WAIT_SECONDS = 5

        /** Room for the batch id and the braces around the entries. */
        const val ENVELOPE_BYTES = 128
    }
}

internal const val QUOTA_EXCEEDED = "quota_exceeded"
/** In the stats of a run: how many deletions its closed plan left waiting for the user. */
internal const val PENDING_DELETIONS = "pendingDeletions"

/** [missingBytes] is not known when the answer that carried it was lost. */
internal fun quotaNote(jobId: String, missingBytes: Long?, now: Instant): StatusNote {
    val json = JSONObject().put("jobId", jobId).put("code", QUOTA_EXCEEDED).putOpt("missingBytes", missingBytes)
    return StatusNote("$QUOTA_EXCEEDED:$jobId", Severity.Error, json.toString(), now)
}
