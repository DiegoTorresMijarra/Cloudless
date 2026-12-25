package app.devicecloud.engine.scan

import app.devicecloud.engine.gate.LeaseLost
import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.gate.RunPermit
import app.devicecloud.engine.platform.AccessState
import app.devicecloud.engine.platform.BaselineState
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.IndexEntry
import app.devicecloud.engine.platform.IndexState
import app.devicecloud.engine.platform.LastProbe
import app.devicecloud.engine.platform.RootIdentity
import app.devicecloud.engine.platform.Severity
import app.devicecloud.engine.platform.SourceKind
import app.devicecloud.engine.platform.SourceProbe
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.SourceRef
import app.devicecloud.engine.platform.SourceState
import app.devicecloud.engine.platform.SourceStateKind
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.platform.StatusNote
import app.devicecloud.engine.protocol.v1.ClientIssueCodes
import app.devicecloud.engine.protocol.v1.DeleteMode
import java.io.IOException
import org.json.JSONObject

/**
 * What a complete scan allows to be taken as deleted. It is not stored: after a process death the next Run
 * scans again and gets it anew.
 *
 * @property volumes volumes whose entries may be deletions; null when the source is not split by volume.
 */
data class DeletionScope(
    val jobId: String,
    val sourceName: String,
    val source: SourceRef,
    val reader: SourceReader,
    val scanId: String,
    val baseline: RootIdentity,
    val volumes: Set<String>?,
)

/**
 * `result.complete` is false when not everything could be seen. Then nothing is taken as deleted and no baseline
 * is set, but the files that were seen are still good, unless [voided].
 *
 * @property voided what was read may not be of the source: the root changed, it could not be examined again
 *   after the scan or a volume was rebuilt. None of its candidates may be used.
 */
data class SourceScanOutcome(val result: ScanResult, val deletions: DeletionScope?, val voided: Boolean = false)

/**
 * Scan of one source with the safeguards of §4.3, §4.5 and §6.4: probe, baseline and what may be deleted.
 *
 * The order of the writes is what keeps a process death harmless: a baseline that no longer holds is removed
 * before scanning; the entries that the new one cannot vouch for are forgotten before it is recorded; and a
 * deletion that was not sent stays in the index, so the next Run finds it again.
 */
class SourceScanner(
    private val gate: RunGate,
    private val clock: EngineClock,
    private val engine: ScanEngine,
    private val settings: ScanSettings = ScanSettings(),
) {
    suspend fun scan(request: ScanRequest, permit: RunPermit, sink: ScanSink): SourceScanOutcome {
        var result = ScanResult(complete = false, stopped = false, entriesFound = 0)
        val scan = Scan(request, permit, sink)
        return try {
            val before = scan.prepare()
            when (val probe = scan.probe(before.baselineIdentity())) {
                is SourceProbe.Ok, is SourceProbe.Changed -> {
                    val first = Found(probe)
                    request.cache?.root(first.identity)
                    val known = scan.invalidate(before, first)
                    result = engine.scan(request, permit, sink)
                    val deletions = scan.conclude(known, first, result)
                    if (scan.voided) result = result.copy(complete = false)
                    SourceScanOutcome(result, deletions, scan.voided)
                }
                else -> {
                    scan.unusable(probe)
                    SourceScanOutcome(result, deletions = null)
                }
            }
        } catch (_: LeaseLost) {
            SourceScanOutcome(result.copy(complete = false, stopped = true), deletions = null)
        }
    }

    /** A probe that found the root. */
    private class Found(probe: SourceProbe) {
        val identity: RootIdentity
        val absent: Set<String>
        val changedVolumes: Set<String>
        val partial: Boolean
        val changedRoot: Boolean = probe is SourceProbe.Changed

        init {
            if (probe is SourceProbe.Ok) {
                identity = probe.identity
                absent = probe.absentVolumes
                changedVolumes = probe.changedVolumes
                partial = probe.partialAccess
            } else {
                probe as SourceProbe.Changed
                identity = probe.identity
                absent = probe.absentVolumes
                changedVolumes = emptySet()
                partial = probe.partialAccess
            }
        }
    }

    private inner class Scan(
        private val request: ScanRequest,
        private val permit: RunPermit,
        private val sink: ScanSink,
    ) {
        private val jobId = request.job.id
        private val sourceName = request.source.name
        private val reference = SourceRef(request.source.clientPath)
        private val reader = request.reader
        private val byVolume = reader.kind == SourceKind.MediaStore
        private val singleDocument = reader.isSingleDocument(reference)
        private val noteKey = "source_suspicious_empty:$jobId:$sourceName"

        /** The last probe says that what was read may not be of the source: the scan does not count. */
        var voided = false
            private set

        /**
         * Forgets what belongs to sources that left the Job, and what was known of this one under another
         * `clientPath` or Device: none of it is a deletion.
         */
        suspend fun prepare(): SourceState = gate.transaction(permit) {
            val names = request.job.sources.map { it.name }.toSet()
            val states = sourceStates(jobId)
            states.filter { it.sourceName !in names }.forEach { forgetSource(it.sourceName) }
            var previous = states.firstOrNull { it.sourceName == sourceName }?.takeIf {
                val same = it.clientPath == request.source.clientPath
                if (!same) forgetSource(sourceName)
                same
            }
            val deviceRoot = request.job.deviceRootNodeId
            if (previous != null && previous.deviceRootNodeId != deviceRoot) {
                // The same folder for another Device: what was read holds, what the server has does not.
                unconfirmSource(jobId, sourceName, settings.batchSize)
                deleteStatusNote(noteKey)
                previous = previous.copy(
                    deviceRootNodeId = deviceRoot,
                    rootIdentity = null,
                    baseline = BaselineState.None,
                    lastFullVerifyAt = null,
                    fullVerifyRequired = true,
                )
            }
            val position = request.job.sources.indexOfFirst { it.name == sourceName }
            val state = previous?.copy(sourcePosition = position) ?: SourceState(
                jobId = jobId,
                sourcePosition = position,
                sourceName = sourceName,
                clientPath = request.source.clientPath,
                kind = kind(),
                deviceRootNodeId = request.job.deviceRootNodeId,
                rootIdentity = null,
                baseline = BaselineState.None,
                accessState = AccessState.Ok,
                lastScanAt = null,
                lastScanComplete = false,
                lastFullVerifyAt = null,
                fullVerifyRequired = false,
                lastProbe = null,
                indexGeneration = config("indexGeneration")?.toLongOrNull() ?: 0,
            )
            state.also { putSourceState(it) }
        }

        private fun StateTransaction.forgetSource(name: String) {
            deleteSource(jobId, name)
            deleteStatusNote("source_suspicious_empty:$jobId:$name")
        }

        private fun kind() = when (reader.kind) {
            SourceKind.Saf -> if (singleDocument) SourceStateKind.SafDocument else SourceStateKind.SafTree
            SourceKind.MediaStore -> SourceStateKind.MediaStore
            SourceKind.Path -> SourceStateKind.Path
        }

        /** Null when the root could not be examined. */
        suspend fun probe(baseline: RootIdentity?): SourceProbe? = try {
            reader.probe(reference, baseline)
        } catch (_: IOException) {
            null
        } catch (_: SecurityException) {
            null
        }

        /** Records why there is nothing to scan; the baseline and the index stay as they are. */
        suspend fun unusable(probe: SourceProbe?) {
            val (code, lastProbe) = when (probe) {
                SourceProbe.NotFound -> ClientIssueCodes.SOURCE_NOT_FOUND to LastProbe.NotFound
                SourceProbe.Unsupported -> ClientIssueCodes.SOURCE_UNSUPPORTED to LastProbe.Unsupported
                SourceProbe.AccessLost -> ClientIssueCodes.CLIENT_SOURCE_ACCESS_LOST to null
                else -> ClientIssueCodes.UNREADABLE to LastProbe.Error
            }
            update {
                it.copy(
                    lastScanAt = clock.wallNow(),
                    lastScanComplete = false,
                    lastProbe = lastProbe ?: it.lastProbe,
                    accessState = if (probe == SourceProbe.AccessLost) AccessState.Lost else it.accessState,
                )
            }
            sink.issue(ScanIssue(null, code))
        }

        /** The root is another one: the index of the old one says nothing about these files, hash included. */
        private suspend fun distrustIndex() {
            eachPage { page ->
                page.forEach {
                    putIndexEntry(it.copy(state = IndexState.Pending, sha256 = null, confirmedAt = null))
                }
                false
            }
        }

        /**
         * Removes from the baseline, before anything is read from the new root or volume, what no longer holds.
         *
         * @return the baseline that is still good to compare with.
         */
        suspend fun invalidate(before: SourceState, found: Found): RootIdentity? {
            val known = before.baselineIdentity()
            val changed: Set<String>
            val remaining: RootIdentity?
            if (byVolume) {
                changed = known?.volumes.orEmpty().keys.filter {
                    it in found.changedVolumes || (it !in found.absent && found.identity.volumes[it].let { now ->
                        now != null && now != known!!.volumes[it]
                    })
                }.toSet()
                remaining = known?.let { RootIdentity(it.root, it.volumes - changed) }
            } else {
                // The index may come from a root that never became the baseline.
                val last = before.indexIdentity ?: known
                val moved = found.changedRoot || (last != null && last != found.identity)
                if (moved) distrustIndex()
                changed = if (moved) setOf("") else emptySet()
                remaining = known.takeUnless { moved }
            }
            update {
                it.copy(
                    rootIdentity = remaining,
                    indexIdentity = found.identity.takeUnless { byVolume },
                    baseline = if (remaining == null) BaselineState.None else BaselineState.Established,
                    accessState = if (found.partial) AccessState.Partial else AccessState.Ok,
                    lastProbe = if (changed.isEmpty()) LastProbe.Ok else LastProbe.Changed,
                )
            }
            if (changed.isNotEmpty()) sink.issue(ScanIssue(null, ClientIssueCodes.SOURCE_CHANGED))
            if (found.partial) sink.issue(ScanIssue(null, ClientIssueCodes.CLIENT_SOURCE_ACCESS_LOST))
            return remaining
        }

        /** Probes again, and only then sets the baseline and says what may be deleted. */
        suspend fun conclude(known: RootIdentity?, first: Found, result: ScanResult): DeletionScope? {
            val again = probe(known)
            if (again !is SourceProbe.Ok && again !is SourceProbe.Changed) {
                voided = true
                unusable(again)
                return null
            }
            val second = Found(again)
            val excluded = HashSet<String>()
            var baseline = known
            if (byVolume) {
                val swapped = first.identity.volumes.keys.filter {
                    val now = second.identity.volumes[it]
                    now != null && now != first.identity.volumes[it]
                }.toSet()
                excluded += first.absent + second.absent + swapped + (first.identity.volumes.keys - second.identity.volumes.keys)
                if (swapped.isNotEmpty()) {
                    voided = true
                    baseline = known?.let { RootIdentity(it.root, it.volumes - swapped) }
                    update { it.copy(rootIdentity = baseline, lastScanComplete = false, lastProbe = LastProbe.Error) }
                }
            } else if (second.identity != first.identity) {
                voided = true
                distrustIndex()
                update {
                    it.copy(
                        rootIdentity = null,
                        baseline = BaselineState.None,
                        lastScanComplete = false,
                        lastProbe = LastProbe.Changed,
                    )
                }
                sink.issue(ScanIssue(null, ClientIssueCodes.SOURCE_CHANGED))
                return null
            }
            if (first.partial || second.partial) {
                update { it.copy(accessState = AccessState.Partial) }
                return null
            }
            if (!result.complete) return null
            return establish(baseline, first.identity, excluded, result)
        }

        private suspend fun establish(
            known: RootIdentity?,
            identity: RootIdentity,
            excluded: Set<String>,
            result: ScanResult,
        ): DeletionScope? {
            // Null stands for the whole source, when it is not split by volume.
            val baselined: Set<String?> = when {
                byVolume -> known?.volumes.orEmpty().keys - excluded
                known != null -> setOf(null)
                else -> emptySet()
            }
            val suspicious = baselined.filter { volume ->
                val empty = if (volume == null) result.entriesFound == 0L else volume !in result.volumesFound
                empty && holdsFiles(volume)
            }.toSet()
            if (suspicious.isNotEmpty()) {
                sink.issue(ScanIssue(null, ClientIssueCodes.SOURCE_SUSPICIOUS_EMPTY))
            }
            noteSuspicious(suspicious.isNotEmpty())
            if (!byVolume && suspicious.isNotEmpty()) {
                update { it.copy(lastProbe = LastProbe.SuspiciousEmpty) }
                return null
            }
            val eligible = baselined - suspicious
            val established: Set<String?> = if (byVolume) identity.volumes.keys - excluded else setOf(null)
            forgetUnvouched(established - baselined)
            val next = if (byVolume) {
                RootIdentity(identity.root, known?.volumes.orEmpty() + identity.volumes.filterKeys { it !in excluded })
            } else {
                identity
            }
            update {
                it.copy(
                    rootIdentity = next,
                    baseline = BaselineState.Established,
                    lastProbe = if (suspicious.isEmpty()) it.lastProbe else LastProbe.SuspiciousEmpty,
                )
            }
            if (request.job.deleteMode != DeleteMode.PROPAGATE || singleDocument || eligible.isEmpty()) return null
            val volumes = if (byVolume) eligible.filterNotNull().toSet() else null
            return DeletionScope(jobId, sourceName, reference, reader, request.scanId, next, volumes)
        }

        /** Entries that the scan did not see where there was no baseline: they are forgotten, never deleted. */
        private suspend fun forgetUnvouched(volumes: Set<String?>) {
            if (volumes.isEmpty()) return
            eachPage { page ->
                page.filter { it.lastSeenScanId != request.scanId && volumeOf(it) in volumes }
                    .forEach { deleteIndexEntry(jobId, sourceName, it.relativePath) }
                false
            }
        }

        private suspend fun holdsFiles(volume: String?): Boolean {
            var found = false
            eachPage { page ->
                found = page.any { it.state != IndexState.DeletionReported && volumeOf(it) == volume }
                found
            }
            return found
        }

        private fun volumeOf(entry: IndexEntry) = if (byVolume) reader.volumeOf(entry.relativePath) else null

        /** Walks the index of the source by pages, one transaction each, until [block] returns true. */
        private suspend fun eachPage(block: StateTransaction.(List<IndexEntry>) -> Boolean) {
            var afterPath: String? = null
            do {
                var done = false
                val page = gate.transaction(permit) {
                    indexEntries(jobId, sourceName, afterPath, settings.batchSize).also { done = block(it) }
                }
                afterPath = page.lastOrNull()?.relativePath
            } while (!done && page.size >= settings.batchSize)
        }

        private suspend fun noteSuspicious(suspicious: Boolean) {
            gate.transaction(permit) {
                if (!suspicious) return@transaction deleteStatusNote(noteKey)
                val json = JSONObject().put("jobId", jobId).put("sourceName", sourceName)
                    .put("code", ClientIssueCodes.SOURCE_SUSPICIOUS_EMPTY).toString()
                putStatusNote(StatusNote(noteKey, Severity.Warning, json, clock.wallNow()))
            }
        }

        private suspend fun update(change: (SourceState) -> SourceState) {
            gate.transaction(permit) {
                sourceStates(jobId).firstOrNull { it.sourceName == sourceName }?.let { putSourceState(change(it)) }
            }
        }
    }

    private fun SourceState.baselineIdentity() = rootIdentity.takeIf { baseline == BaselineState.Established }
}

/** `IndexEntry.lastResult` of an entry whose hash holds but which the server does not have under this name. */
internal const val MOVED = "moved"

/** Null when it is a deletion already reported, which stays as it is. */
internal fun IndexEntry.unconfirmed(): IndexEntry? =
    if (state == IndexState.DeletionReported) null else copy(state = IndexState.Pending, lastResult = MOVED, confirmedAt = null)

internal fun StateTransaction.unconfirmSource(jobId: String, sourceName: String, pageSize: Int) {
    var after: String? = null
    do {
        val page = indexEntries(jobId, sourceName, after, pageSize)
        page.forEach { entry -> entry.unconfirmed()?.let(::putIndexEntry) }
        after = page.lastOrNull()?.relativePath
    } while (page.size >= pageSize)
}
