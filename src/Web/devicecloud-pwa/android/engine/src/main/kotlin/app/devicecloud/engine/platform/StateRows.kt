package app.devicecloud.engine.platform

import java.time.Duration
import java.time.Instant

data class JobCopy(val jobId: String, val revision: Long, val enabled: Boolean, val json: String, val receivedAt: Instant)

enum class SourceStateKind { SafTree, SafDocument, MediaStore, Path }

enum class BaselineState { None, Established }

enum class AccessState { Ok, Lost, Partial }

enum class LastProbe { Ok, NotFound, Unsupported, Changed, SuspiciousEmpty, Error }

data class SourceState(
    val jobId: String,
    val sourcePosition: Int,
    val sourceName: String,
    val clientPath: String,
    val kind: SourceStateKind,
    val deviceRootNodeId: String,
    /** Holds both `RootIdentity` and, for MediaStore, `VolumeIdentities`. */
    val rootIdentity: RootIdentity?,
    val baseline: BaselineState,
    val accessState: AccessState,
    val lastScanAt: Instant?,
    val lastScanComplete: Boolean,
    val lastFullVerifyAt: Instant?,
    val fullVerifyRequired: Boolean,
    val lastProbe: LastProbe?,
    val indexGeneration: Long,
    /**
     * The root the hashes of the index were read from, apart from the baseline: a source that never had one can
     * still be replaced. Null on MediaStore.
     */
    val indexIdentity: RootIdentity? = null,
)

enum class IndexState { Pending, Confirmed, DeletionReported }

data class IndexEntry(
    val jobId: String,
    val sourceName: String,
    val relativePath: String,
    val size: Long,
    val mtimeUtc: Instant,
    val sha256: String?,
    val state: IndexState,
    val lastResult: String?,
    val lastSeenScanId: String,
    val confirmedAt: Instant?,
    val changeSeenAtUtc: Instant?,
)

enum class RunKind { Normal, FullVerify, Continuation }

enum class RunPhase(val isFinal: Boolean = false) {
    Scanning, Planning, Closing, Uploading, Completing, Done(true), Failed(true), Cancelled(true)
}

data class LocalRun(
    val id: String,
    val jobId: String,
    val jobRevision: Long,
    val serverRunId: String?,
    val trigger: String,
    val kind: RunKind,
    val phase: RunPhase,
    val scanId: String,
    val startedAt: Instant,
    val finishedAt: Instant?,
    val endReason: String?,
    val statsJson: String?,
)

enum class BatchState { Pending, Accepted }

data class LocalRunBatch(
    val localRunId: String,
    val seq: Long,
    val batchId: String,
    val entryCount: Int,
    val deletionCount: Int,
    val state: BatchState,
)

enum class PlanItemKind { File, Deletion }

data class LocalRunEntry(
    val localRunId: String,
    val seq: Long,
    val sourceName: String,
    val relativePath: String,
    val kind: PlanItemKind,
    val size: Long?,
    val mtimeUtc: Instant?,
    val sha256: String?,
    val entryId: String?,
    val result: String?,
    val uploadId: String?,
    val tusLocation: String?,
    val attempts: Int,
    /** What the index keeps for a file: the time of the source and when a change was seen (§6.6). */
    val sourceMtimeUtc: Instant? = null,
    val changeSeenAtUtc: Instant? = null,
)

data class LocalRunIssue(
    val localRunId: String,
    val seq: Long,
    val sourceName: String,
    val relativePath: String?,
    val code: String,
)

data class PendingPlanItem(
    val jobId: String,
    val seq: Long,
    val sourceName: String,
    val relativePath: String,
    val kind: PlanItemKind,
    val size: Long?,
    val mtimeUtc: Instant?,
    val sha256: String?,
    val sourceMtimeUtc: Instant? = null,
    val changeSeenAtUtc: Instant? = null,
)

enum class LeaseKind { Worker, UserInitiated, Foreground }

data class RunLease(
    val ownerId: String,
    val ownerBootId: String,
    val kind: LeaseKind,
    val acquiredAt: Instant,
    /** For people and logs; expiry is measured with [heartbeatElapsed]. */
    val heartbeatAt: Instant,
    /** `elapsedRealtime` of the last heartbeat; only comparable within the boot [ownerBootId]. */
    val heartbeatElapsed: Duration,
)

data class PendingUserRun(val jobId: String, val requestedAt: Instant)

data class AlertState(val kind: AlertKind, val key: String, val lastShownAt: Instant)

enum class Severity { Info, Warning, Error }

data class StatusNote(val key: String, val severity: Severity, val json: String, val at: Instant)
