package app.devicecloud.engine.protocol.v1

import java.time.Instant
import org.json.JSONObject

enum class ScheduleKind(val wire: String) { INTERVAL("interval"), CRON("cron") }

enum class DeleteMode(val wire: String) { KEEP("keep"), PROPAGATE("propagate") }

enum class RunTrigger(val wire: String) { SCHEDULED("scheduled"), MANUAL("manual") }

enum class RunState(val wire: String) {
    PLANNING("planning"),
    UPLOADING("uploading"),
    COMPLETED("completed"),
    COMPLETED_WITH_ERRORS("completed_with_errors"),
    CANCELLED("cancelled"),
    ABANDONED("abandoned"),
    FAILED("failed"),
}

enum class PlanPhase(val wire: String) { OPEN("open"), CLOSING("closing"), LINKING("linking") }

enum class IssueSeverity(val wire: String) { ERROR("error"), WARNING("warning") }

data class ProtocolLimits(
    val batchMaxEntries: Int,
    val batchMaxBytes: Int,
    val planMaxEntries: Int,
    val pathMaxChars: Int,
    val pathMaxSegments: Int,
    val maxFileBytes: Long,
    val maxPatchBytes: Long,
    val maxConcurrentUploads: Int,
    val requestsPerMinute: Int,
    val tusRequestsPerMinute: Int,
    val runInactivityMinutes: Int,
    val maxRunDays: Int,
    val restoreRequestsPerMinute: Int,
    val maxConcurrentRestoreDownloads: Int,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): ProtocolLimits = TODO()
    }
}

data class ProtocolInfo(
    val current: Int,
    val minimum: Int,
    val supported: List<Int>,
    val limits: ProtocolLimits,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): ProtocolInfo = TODO()
    }
}

data class ProtocolUnsupportedProblem(
    val code: String,
    val minimum: Int,
    val current: Int,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): ProtocolUnsupportedProblem = TODO()
    }
}

data class AgentFilters(
    val include: List<String>,
    val exclude: List<String>,
    val maxFileSizeBytes: Long?,
    val excludeHidden: Boolean,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): AgentFilters = TODO()
    }
}

data class AgentSchedule(
    val kind: ScheduleKind,
    val intervalMinutes: Int?,
    val cron: String?,
    val timeZone: String,
    val wifiOnly: Boolean,
    val chargingOnly: Boolean,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): AgentSchedule = TODO()
    }
}

data class AgentJobSource(
    val name: String,
    val clientPath: String,
    val filters: AgentFilters?,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): AgentJobSource = TODO()
    }
}

data class AgentJob(
    val id: String,
    val name: String,
    val revision: Int,
    val enabled: Boolean,
    val deviceRootNodeId: String,
    val deleteMode: DeleteMode,
    val schedule: AgentSchedule,
    val sources: List<AgentJobSource>,
    val filters: AgentFilters?,
    val runRequested: Boolean,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): AgentJob = TODO()
    }
}

data class AgentDeviceSettings(
    val uploadBandwidthLimitBytesPerSecond: Long?,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): AgentDeviceSettings = TODO()
    }
}

data class DeviceJobsResponse(
    val deviceId: String,
    val serverTime: Instant,
    val jobs: List<AgentJob>,
    val device: AgentDeviceSettings?,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): DeviceJobsResponse = TODO()
    }
}

data class OpenRunRequest(
    val jobId: String,
    val trigger: RunTrigger,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): OpenRunRequest = TODO()
    }
}

data class RunDto(
    val id: String,
    val jobId: String,
    val state: RunState,
    val planPhase: PlanPhase?,
    val jobRevision: Int,
    val startedAt: Instant,
    val acceptedBatches: Int,
    val acceptedEntries: Int,
    val resumed: Boolean? = null,
    val endReason: String? = null,
    val finishedAt: Instant? = null,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): RunDto = TODO()
    }
}

data class ManifestFileEntry(
    val source: String,
    val path: String,
    val size: Long,
    val mtime: Instant,
    val sha256: ContentHash,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): ManifestFileEntry = TODO()
    }
}

data class ManifestDeletionEntry(
    val source: String,
    val path: String,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): ManifestDeletionEntry = TODO()
    }
}

data class ManifestBatchRequest(
    val batchId: String,
    val entries: List<ManifestFileEntry>,
    val deletions: List<ManifestDeletionEntry>,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): ManifestBatchRequest = TODO()
    }
}

data class FileEntryResult(
    val index: Int,
    val entryId: String?,
    val result: String,
    val uploadId: String? = null,
    val code: String? = null,
    val warnings: List<String>? = null,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): FileEntryResult = TODO()
    }
}

data class DeletionEntryResult(
    val index: Int,
    val entryId: String?,
    val result: String,
    val code: String? = null,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): DeletionEntryResult = TODO()
    }
}

data class ManifestBatchResponse(
    val batchId: String,
    val entries: List<FileEntryResult>,
    val deletions: List<DeletionEntryResult>,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): ManifestBatchResponse = TODO()
    }
}

data class ClosePlanRequest(
    val batchCount: Int,
    val entryCount: Int,
    val deletionCount: Int,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): ClosePlanRequest = TODO()
    }
}

data class DeletionSummary(
    val trashed: Int,
    val pendingConfirmation: Int,
    val notFound: Int,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): DeletionSummary = TODO()
    }
}

data class ClosePlanResponse(
    val phase: String,
    val linked: Int? = null,
    val remaining: Int? = null,
    val pendingUploads: Int? = null,
    val convertedToUpload: Int? = null,
    val deletions: DeletionSummary? = null,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): ClosePlanResponse = TODO()
    }
}

data class QuotaShortfall(
    val scope: String,
    val requiredBytes: Long,
    val availableBytes: Long,
    val missingBytes: Long,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): QuotaShortfall = TODO()
    }
}

data class PendingUpload(
    val entryId: String,
    val source: String,
    val path: String,
    val size: Long,
    val sha256: ContentHash,
    val uploadId: String,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): PendingUpload = TODO()
    }
}

data class PendingUploadsResponse(
    val items: List<PendingUpload>,
    val nextCursor: String?,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): PendingUploadsResponse = TODO()
    }
}

data class UploadError(
    val code: String,
    val retryable: Boolean,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): UploadError = TODO()
    }
}

data class UploadStatus(
    val uploadId: String,
    val state: String,
    val offset: Long,
    val size: Long,
    val result: String? = null,
    val versionId: String? = null,
    val nodeId: String? = null,
    val error: UploadError? = null,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): UploadStatus = TODO()
    }
}

data class ReplanRequest(
    val entryId: String,
    val size: Long,
    val mtime: Instant,
    val sha256: ContentHash,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): ReplanRequest = TODO()
    }
}

data class ReplanResponse(
    val result: String,
    val uploadId: String? = null,
    val code: String? = null,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): ReplanResponse = TODO()
    }
}

data class ClientIssue(
    val source: String,
    val path: String,
    val code: String,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): ClientIssue = TODO()
    }
}

data class CompleteRunRequest(
    val clientIssues: List<ClientIssue>,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): CompleteRunRequest = TODO()
    }
}

data class RunStats(
    val seen: Int,
    val unchanged: Int,
    val linked: Int,
    val uploaded: Int,
    val uploadedBytes: Long,
    val linkedBytes: Long,
    val deleted: Int,
    val deletionPending: Int,
    val deletionNotFound: Int,
    val errorsByCode: Map<String, Int>,
    val warningsByCode: Map<String, Int>,
    val skippedChanging: Int,
    val notUploaded: Int,
    val lateCommits: Int,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): RunStats = TODO()
    }
}

data class RunIssue(
    val path: String,
    val code: String,
    val severity: IssueSeverity,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): RunIssue = TODO()
    }
}

data class RunReport(
    val runId: String,
    val state: RunState,
    val stats: RunStats,
    val issues: List<RunIssue>,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): RunReport = TODO()
    }
}

data class CancelRunRequest(
    val failed: Boolean,
    val reason: String?,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): CancelRunRequest = TODO()
    }
}

data class AgentReleaseProtocol(
    val current: Int,
    val minimum: Int,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): AgentReleaseProtocol = TODO()
    }
}

data class AgentPackage(
    val product: String,
    val os: String,
    val arch: String,
    val kind: String,
    val fileName: String,
    val size: Long,
    val sha256: ContentHash,
    val downloadUrl: String,
    val signatureUrl: String,
    val androidVersionCode: Long? = null,
    val androidMinSdk: Int? = null,
    val signingCertificateSha256: String? = null,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): AgentPackage = TODO()
    }
}

data class AgentReleaseCatalog(
    val version: String?,
    val publishedAt: Instant?,
    val protocol: AgentReleaseProtocol?,
    val packages: List<AgentPackage>,
    val signingPublicKey: String?,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): AgentReleaseCatalog = TODO()
    }
}

data class UnlinkDeviceRequest(
    val revoke: Boolean,
) {
    fun toJson(): JSONObject = TODO()

    companion object {
        fun fromJson(json: JSONObject): UnlinkDeviceRequest = TODO()
    }
}

/** The body of `POST /api/uploads/{id}/finalize`: `200` with the outcome, `202` while the server is still at it. */
sealed interface UploadFinalizeResponse {
    fun toJson(): JSONObject

    data class Committed(val result: String, val versionId: String?) : UploadFinalizeResponse {
        override fun toJson(): JSONObject = TODO()
    }

    data class Finalizing(val state: String) : UploadFinalizeResponse {
        override fun toJson(): JSONObject = TODO()
    }

    companion object {
        fun fromJson(json: JSONObject): UploadFinalizeResponse = TODO()
    }
}
