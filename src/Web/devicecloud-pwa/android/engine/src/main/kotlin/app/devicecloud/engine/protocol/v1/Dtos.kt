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
    fun toJson(): JSONObject = JSONObject()
        .put("batchMaxEntries", batchMaxEntries)
        .put("batchMaxBytes", batchMaxBytes)
        .put("planMaxEntries", planMaxEntries)
        .put("pathMaxChars", pathMaxChars)
        .put("pathMaxSegments", pathMaxSegments)
        .put("maxFileBytes", maxFileBytes)
        .put("maxPatchBytes", maxPatchBytes)
        .put("maxConcurrentUploads", maxConcurrentUploads)
        .put("requestsPerMinute", requestsPerMinute)
        .put("tusRequestsPerMinute", tusRequestsPerMinute)
        .put("runInactivityMinutes", runInactivityMinutes)
        .put("maxRunDays", maxRunDays)
        .put("restoreRequestsPerMinute", restoreRequestsPerMinute)
        .put("maxConcurrentRestoreDownloads", maxConcurrentRestoreDownloads)

    companion object {
        fun fromJson(json: JSONObject): ProtocolLimits = json.read("ProtocolLimits") {
            ProtocolLimits(
                batchMaxEntries = int("batchMaxEntries"),
                batchMaxBytes = int("batchMaxBytes"),
                planMaxEntries = int("planMaxEntries"),
                pathMaxChars = int("pathMaxChars"),
                pathMaxSegments = int("pathMaxSegments"),
                maxFileBytes = long("maxFileBytes"),
                maxPatchBytes = long("maxPatchBytes"),
                maxConcurrentUploads = int("maxConcurrentUploads"),
                requestsPerMinute = int("requestsPerMinute"),
                tusRequestsPerMinute = int("tusRequestsPerMinute"),
                runInactivityMinutes = int("runInactivityMinutes"),
                maxRunDays = int("maxRunDays"),
                restoreRequestsPerMinute = int("restoreRequestsPerMinute"),
                maxConcurrentRestoreDownloads = int("maxConcurrentRestoreDownloads"),
            )
        }
    }
}

data class ProtocolInfo(
    val current: Int,
    val minimum: Int,
    val supported: List<Int>,
    val limits: ProtocolLimits,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("current", current)
        .put("minimum", minimum)
        .put("supported", array(supported))
        .put("limits", limits.toJson())

    companion object {
        fun fromJson(json: JSONObject): ProtocolInfo = json.read("ProtocolInfo") {
            ProtocolInfo(
                current = int("current"),
                minimum = int("minimum"),
                supported = ints("supported"),
                limits = dto("limits", ProtocolLimits::fromJson),
            )
        }
    }
}

data class ProtocolUnsupportedProblem(
    val code: String,
    val minimum: Int,
    val current: Int,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("code", code)
        .put("minimum", minimum)
        .put("current", current)

    companion object {
        fun fromJson(json: JSONObject): ProtocolUnsupportedProblem = json.read("ProtocolUnsupportedProblem") {
            ProtocolUnsupportedProblem(
                code = string("code"),
                minimum = int("minimum"),
                current = int("current"),
            )
        }
    }
}

data class AgentFilters(
    val include: List<String>,
    val exclude: List<String>,
    val maxFileSizeBytes: Long?,
    val excludeHidden: Boolean,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("include", array(include))
        .put("exclude", array(exclude))
        .putNullable("maxFileSizeBytes", maxFileSizeBytes)
        .put("excludeHidden", excludeHidden)

    companion object {
        fun fromJson(json: JSONObject): AgentFilters = json.read("AgentFilters") {
            AgentFilters(
                include = strings("include"),
                exclude = strings("exclude"),
                maxFileSizeBytes = optionalLong("maxFileSizeBytes"),
                excludeHidden = boolean("excludeHidden"),
            )
        }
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
    fun toJson(): JSONObject = JSONObject()
        .put("kind", kind.wire)
        .putNullable("intervalMinutes", intervalMinutes)
        .putNullable("cron", cron)
        .put("timeZone", timeZone)
        .put("wifiOnly", wifiOnly)
        .put("chargingOnly", chargingOnly)

    companion object {
        fun fromJson(json: JSONObject): AgentSchedule = json.read("AgentSchedule") {
            AgentSchedule(
                kind = enumeration("kind", ScheduleKind.entries) { it.wire },
                intervalMinutes = optionalInt("intervalMinutes"),
                cron = optionalString("cron"),
                timeZone = string("timeZone"),
                wifiOnly = boolean("wifiOnly"),
                chargingOnly = boolean("chargingOnly"),
            )
        }
    }
}

data class AgentJobSource(
    val name: String,
    val clientPath: String,
    val filters: AgentFilters?,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("name", name)
        .put("clientPath", clientPath)
        .putNullable("filters", filters?.toJson())

    companion object {
        fun fromJson(json: JSONObject): AgentJobSource = json.read("AgentJobSource") {
            AgentJobSource(
                name = string("name"),
                clientPath = string("clientPath"),
                filters = optionalDto("filters", AgentFilters::fromJson),
            )
        }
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
    fun toJson(): JSONObject = JSONObject()
        .put("id", id)
        .put("name", name)
        .put("revision", revision)
        .put("enabled", enabled)
        .put("deviceRootNodeId", deviceRootNodeId)
        .put("deleteMode", deleteMode.wire)
        .put("schedule", schedule.toJson())
        .put("sources", array(sources.map { it.toJson() }))
        .putNullable("filters", filters?.toJson())
        .put("runRequested", runRequested)

    companion object {
        fun fromJson(json: JSONObject): AgentJob = json.read("AgentJob") {
            AgentJob(
                id = string("id"),
                name = string("name"),
                revision = int("revision"),
                enabled = boolean("enabled"),
                deviceRootNodeId = string("deviceRootNodeId"),
                deleteMode = enumeration("deleteMode", DeleteMode.entries) { it.wire },
                schedule = dto("schedule", AgentSchedule::fromJson),
                sources = list("sources", AgentJobSource::fromJson),
                filters = optionalDto("filters", AgentFilters::fromJson),
                runRequested = boolean("runRequested"),
            )
        }
    }
}

data class AgentDeviceSettings(
    val uploadBandwidthLimitBytesPerSecond: Long?,
) {
    fun toJson(): JSONObject = JSONObject()
        .putNullable("uploadBandwidthLimitBytesPerSecond", uploadBandwidthLimitBytesPerSecond)

    companion object {
        fun fromJson(json: JSONObject): AgentDeviceSettings = json.read("AgentDeviceSettings") {
            AgentDeviceSettings(
                uploadBandwidthLimitBytesPerSecond = optionalLong("uploadBandwidthLimitBytesPerSecond"),
            )
        }
    }
}

data class DeviceJobsResponse(
    val deviceId: String,
    val serverTime: Instant,
    val jobs: List<AgentJob>,
    val device: AgentDeviceSettings?,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("deviceId", deviceId)
        .put("serverTime", ProtocolDates.format(serverTime))
        .put("jobs", array(jobs.map { it.toJson() }))
        .putNullable("device", device?.toJson())

    companion object {
        fun fromJson(json: JSONObject): DeviceJobsResponse = json.read("DeviceJobsResponse") {
            DeviceJobsResponse(
                deviceId = string("deviceId"),
                serverTime = instant("serverTime"),
                jobs = list("jobs", AgentJob::fromJson),
                device = optionalDto("device", AgentDeviceSettings::fromJson),
            )
        }
    }
}

data class OpenRunRequest(
    val jobId: String,
    val trigger: RunTrigger,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("jobId", jobId)
        .put("trigger", trigger.wire)

    companion object {
        fun fromJson(json: JSONObject): OpenRunRequest = json.read("OpenRunRequest") {
            OpenRunRequest(
                jobId = string("jobId"),
                trigger = enumeration("trigger", RunTrigger.entries) { it.wire },
            )
        }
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
    fun toJson(): JSONObject = JSONObject()
        .put("id", id)
        .put("jobId", jobId)
        .put("state", state.wire)
        .putNullable("planPhase", planPhase?.wire)
        .put("jobRevision", jobRevision)
        .put("startedAt", ProtocolDates.format(startedAt))
        .put("acceptedBatches", acceptedBatches)
        .put("acceptedEntries", acceptedEntries)
        .putPresent("resumed", resumed)
        .putPresent("endReason", endReason)
        .putPresent("finishedAt", finishedAt?.let(ProtocolDates::format))

    companion object {
        fun fromJson(json: JSONObject): RunDto = json.read("RunDto") {
            RunDto(
                id = string("id"),
                jobId = string("jobId"),
                state = enumeration("state", RunState.entries) { it.wire },
                planPhase = optionalEnumeration("planPhase", PlanPhase.entries) { it.wire },
                jobRevision = int("jobRevision"),
                startedAt = instant("startedAt"),
                acceptedBatches = int("acceptedBatches"),
                acceptedEntries = int("acceptedEntries"),
                resumed = optionalBoolean("resumed"),
                endReason = optionalString("endReason"),
                finishedAt = optionalInstant("finishedAt"),
            )
        }
    }
}

data class ManifestFileEntry(
    val source: String,
    val path: String,
    val size: Long,
    val mtime: Instant,
    val sha256: ContentHash,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("source", source)
        .put("path", path)
        .put("size", size)
        .put("mtime", ProtocolDates.format(mtime))
        .put("sha256", sha256.toString())

    companion object {
        fun fromJson(json: JSONObject): ManifestFileEntry = json.read("ManifestFileEntry") {
            ManifestFileEntry(
                source = string("source"),
                path = string("path"),
                size = long("size"),
                mtime = instant("mtime"),
                sha256 = hash("sha256"),
            )
        }
    }
}

data class ManifestDeletionEntry(
    val source: String,
    val path: String,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("source", source)
        .put("path", path)

    companion object {
        fun fromJson(json: JSONObject): ManifestDeletionEntry = json.read("ManifestDeletionEntry") {
            ManifestDeletionEntry(
                source = string("source"),
                path = string("path"),
            )
        }
    }
}

data class ManifestBatchRequest(
    val batchId: String,
    val entries: List<ManifestFileEntry>,
    val deletions: List<ManifestDeletionEntry>,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("batchId", batchId)
        .put("entries", array(entries.map { it.toJson() }))
        .put("deletions", array(deletions.map { it.toJson() }))

    companion object {
        fun fromJson(json: JSONObject): ManifestBatchRequest = json.read("ManifestBatchRequest") {
            ManifestBatchRequest(
                batchId = string("batchId"),
                entries = list("entries", ManifestFileEntry::fromJson),
                deletions = list("deletions", ManifestDeletionEntry::fromJson),
            )
        }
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
    fun toJson(): JSONObject = JSONObject()
        .put("index", index)
        .putNullable("entryId", entryId)
        .put("result", result)
        .putPresent("uploadId", uploadId)
        .putPresent("code", code)
        .putPresent("warnings", warnings?.let(::array))

    companion object {
        fun fromJson(json: JSONObject): FileEntryResult = json.read("FileEntryResult") {
            FileEntryResult(
                index = int("index"),
                entryId = optionalString("entryId"),
                result = string("result"),
                uploadId = optionalString("uploadId"),
                code = optionalString("code"),
                warnings = optionalStrings("warnings"),
            )
        }
    }
}

data class DeletionEntryResult(
    val index: Int,
    val entryId: String?,
    val result: String,
    val code: String? = null,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("index", index)
        .putNullable("entryId", entryId)
        .put("result", result)
        .putPresent("code", code)

    companion object {
        fun fromJson(json: JSONObject): DeletionEntryResult = json.read("DeletionEntryResult") {
            DeletionEntryResult(
                index = int("index"),
                entryId = optionalString("entryId"),
                result = string("result"),
                code = optionalString("code"),
            )
        }
    }
}

data class ManifestBatchResponse(
    val batchId: String,
    val entries: List<FileEntryResult>,
    val deletions: List<DeletionEntryResult>,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("batchId", batchId)
        .put("entries", array(entries.map { it.toJson() }))
        .put("deletions", array(deletions.map { it.toJson() }))

    companion object {
        fun fromJson(json: JSONObject): ManifestBatchResponse = json.read("ManifestBatchResponse") {
            ManifestBatchResponse(
                batchId = string("batchId"),
                entries = list("entries", FileEntryResult::fromJson),
                deletions = list("deletions", DeletionEntryResult::fromJson),
            )
        }
    }
}

data class ClosePlanRequest(
    val batchCount: Int,
    val entryCount: Int,
    val deletionCount: Int,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("batchCount", batchCount)
        .put("entryCount", entryCount)
        .put("deletionCount", deletionCount)

    companion object {
        fun fromJson(json: JSONObject): ClosePlanRequest = json.read("ClosePlanRequest") {
            ClosePlanRequest(
                batchCount = int("batchCount"),
                entryCount = int("entryCount"),
                deletionCount = int("deletionCount"),
            )
        }
    }
}

data class DeletionSummary(
    val trashed: Int,
    val pendingConfirmation: Int,
    val notFound: Int,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("trashed", trashed)
        .put("pendingConfirmation", pendingConfirmation)
        .put("notFound", notFound)

    companion object {
        fun fromJson(json: JSONObject): DeletionSummary = json.read("DeletionSummary") {
            DeletionSummary(
                trashed = int("trashed"),
                pendingConfirmation = int("pendingConfirmation"),
                notFound = int("notFound"),
            )
        }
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
    fun toJson(): JSONObject = JSONObject()
        .put("phase", phase)
        .putPresent("linked", linked)
        .putPresent("remaining", remaining)
        .putPresent("pendingUploads", pendingUploads)
        .putPresent("convertedToUpload", convertedToUpload)
        .putPresent("deletions", deletions?.toJson())

    companion object {
        fun fromJson(json: JSONObject): ClosePlanResponse = json.read("ClosePlanResponse") {
            ClosePlanResponse(
                phase = string("phase"),
                linked = optionalInt("linked"),
                remaining = optionalInt("remaining"),
                pendingUploads = optionalInt("pendingUploads"),
                convertedToUpload = optionalInt("convertedToUpload"),
                deletions = optionalDto("deletions", DeletionSummary::fromJson),
            )
        }
    }
}

data class QuotaShortfall(
    val scope: String,
    val requiredBytes: Long,
    val availableBytes: Long,
    val missingBytes: Long,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("scope", scope)
        .put("requiredBytes", requiredBytes)
        .put("availableBytes", availableBytes)
        .put("missingBytes", missingBytes)

    companion object {
        fun fromJson(json: JSONObject): QuotaShortfall = json.read("QuotaShortfall") {
            QuotaShortfall(
                scope = string("scope"),
                requiredBytes = long("requiredBytes"),
                availableBytes = long("availableBytes"),
                missingBytes = long("missingBytes"),
            )
        }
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
    fun toJson(): JSONObject = JSONObject()
        .put("entryId", entryId)
        .put("source", source)
        .put("path", path)
        .put("size", size)
        .put("sha256", sha256.toString())
        .put("uploadId", uploadId)

    companion object {
        fun fromJson(json: JSONObject): PendingUpload = json.read("PendingUpload") {
            PendingUpload(
                entryId = string("entryId"),
                source = string("source"),
                path = string("path"),
                size = long("size"),
                sha256 = storedHash("sha256"),
                uploadId = string("uploadId"),
            )
        }
    }
}

data class PendingUploadsResponse(
    val items: List<PendingUpload>,
    val nextCursor: String?,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("items", array(items.map { it.toJson() }))
        .putNullable("nextCursor", nextCursor)

    companion object {
        fun fromJson(json: JSONObject): PendingUploadsResponse = json.read("PendingUploadsResponse") {
            PendingUploadsResponse(
                items = list("items", PendingUpload::fromJson),
                nextCursor = optionalString("nextCursor"),
            )
        }
    }
}

data class UploadError(
    val code: String,
    val retryable: Boolean,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("code", code)
        .put("retryable", retryable)

    companion object {
        fun fromJson(json: JSONObject): UploadError = json.read("UploadError") {
            UploadError(
                code = string("code"),
                retryable = boolean("retryable"),
            )
        }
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
    fun toJson(): JSONObject = JSONObject()
        .put("uploadId", uploadId)
        .put("state", state)
        .put("offset", offset)
        .put("size", size)
        .putPresent("result", result)
        .putPresent("versionId", versionId)
        .putPresent("nodeId", nodeId)
        .putPresent("error", error?.toJson())

    companion object {
        fun fromJson(json: JSONObject): UploadStatus = json.read("UploadStatus") {
            UploadStatus(
                uploadId = string("uploadId"),
                state = string("state"),
                offset = long("offset"),
                size = long("size"),
                result = optionalString("result"),
                versionId = optionalString("versionId"),
                nodeId = optionalString("nodeId"),
                error = optionalDto("error", UploadError::fromJson),
            )
        }
    }
}

data class ReplanRequest(
    val entryId: String,
    val size: Long,
    val mtime: Instant,
    val sha256: ContentHash,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("entryId", entryId)
        .put("size", size)
        .put("mtime", ProtocolDates.format(mtime))
        .put("sha256", sha256.toString())

    companion object {
        fun fromJson(json: JSONObject): ReplanRequest = json.read("ReplanRequest") {
            ReplanRequest(
                entryId = string("entryId"),
                size = long("size"),
                mtime = instant("mtime"),
                sha256 = hash("sha256"),
            )
        }
    }
}

data class ReplanResponse(
    val result: String,
    val uploadId: String? = null,
    val code: String? = null,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("result", result)
        .putPresent("uploadId", uploadId)
        .putPresent("code", code)

    companion object {
        fun fromJson(json: JSONObject): ReplanResponse = json.read("ReplanResponse") {
            ReplanResponse(
                result = string("result"),
                uploadId = optionalString("uploadId"),
                code = optionalString("code"),
            )
        }
    }
}

data class ClientIssue(
    val source: String,
    val path: String,
    val code: String,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("source", source)
        .put("path", path)
        .put("code", code)

    companion object {
        fun fromJson(json: JSONObject): ClientIssue = json.read("ClientIssue") {
            ClientIssue(
                source = string("source"),
                path = string("path"),
                code = string("code"),
            )
        }
    }
}

data class CompleteRunRequest(
    val clientIssues: List<ClientIssue>,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("clientIssues", array(clientIssues.map { it.toJson() }))

    companion object {
        fun fromJson(json: JSONObject): CompleteRunRequest = json.read("CompleteRunRequest") {
            CompleteRunRequest(
                clientIssues = list("clientIssues", ClientIssue::fromJson),
            )
        }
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
    fun toJson(): JSONObject = JSONObject()
        .put("seen", seen)
        .put("unchanged", unchanged)
        .put("linked", linked)
        .put("uploaded", uploaded)
        .put("uploadedBytes", uploadedBytes)
        .put("linkedBytes", linkedBytes)
        .put("deleted", deleted)
        .put("deletionPending", deletionPending)
        .put("deletionNotFound", deletionNotFound)
        .put("errorsByCode", JSONObject().also { json -> errorsByCode.forEach { (key, value) -> json.put(key, value) } })
        .put("warningsByCode", JSONObject().also { json -> warningsByCode.forEach { (key, value) -> json.put(key, value) } })
        .put("skippedChanging", skippedChanging)
        .put("notUploaded", notUploaded)
        .put("lateCommits", lateCommits)

    companion object {
        fun fromJson(json: JSONObject): RunStats = json.read("RunStats") {
            RunStats(
                seen = int("seen"),
                unchanged = int("unchanged"),
                linked = int("linked"),
                uploaded = int("uploaded"),
                uploadedBytes = long("uploadedBytes"),
                linkedBytes = long("linkedBytes"),
                deleted = int("deleted"),
                deletionPending = int("deletionPending"),
                deletionNotFound = int("deletionNotFound"),
                errorsByCode = counts("errorsByCode"),
                warningsByCode = counts("warningsByCode"),
                skippedChanging = int("skippedChanging"),
                notUploaded = int("notUploaded"),
                lateCommits = int("lateCommits"),
            )
        }
    }
}

data class RunIssue(
    val path: String,
    val code: String,
    val severity: IssueSeverity,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("path", path)
        .put("code", code)
        .put("severity", severity.wire)

    companion object {
        fun fromJson(json: JSONObject): RunIssue = json.read("RunIssue") {
            RunIssue(
                path = string("path"),
                code = string("code"),
                severity = enumeration("severity", IssueSeverity.entries) { it.wire },
            )
        }
    }
}

data class RunReport(
    val runId: String,
    val state: RunState,
    val stats: RunStats,
    val issues: List<RunIssue>,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("runId", runId)
        .put("state", state.wire)
        .put("stats", stats.toJson())
        .put("issues", array(issues.map { it.toJson() }))

    companion object {
        fun fromJson(json: JSONObject): RunReport = json.read("RunReport") {
            RunReport(
                runId = string("runId"),
                state = enumeration("state", RunState.entries) { it.wire },
                stats = dto("stats", RunStats::fromJson),
                issues = list("issues", RunIssue::fromJson),
            )
        }
    }
}

data class CancelRunRequest(
    val failed: Boolean,
    val reason: String?,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("failed", failed)
        .putNullable("reason", reason)

    companion object {
        fun fromJson(json: JSONObject): CancelRunRequest = json.read("CancelRunRequest") {
            CancelRunRequest(
                failed = boolean("failed"),
                reason = optionalString("reason"),
            )
        }
    }
}

data class AgentReleaseProtocol(
    val current: Int,
    val minimum: Int,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("current", current)
        .put("minimum", minimum)

    companion object {
        fun fromJson(json: JSONObject): AgentReleaseProtocol = json.read("AgentReleaseProtocol") {
            AgentReleaseProtocol(
                current = int("current"),
                minimum = int("minimum"),
            )
        }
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
    fun toJson(): JSONObject = JSONObject()
        .put("product", product)
        .put("os", os)
        .put("arch", arch)
        .put("kind", kind)
        .put("fileName", fileName)
        .put("size", size)
        .put("sha256", sha256.toString())
        .put("downloadUrl", downloadUrl)
        .put("signatureUrl", signatureUrl)
        .putPresent("androidVersionCode", androidVersionCode)
        .putPresent("androidMinSdk", androidMinSdk)
        .putPresent("signingCertificateSha256", signingCertificateSha256)

    companion object {
        fun fromJson(json: JSONObject): AgentPackage = json.read("AgentPackage") {
            AgentPackage(
                product = string("product"),
                os = string("os"),
                arch = string("arch"),
                kind = string("kind"),
                fileName = string("fileName"),
                size = long("size"),
                sha256 = hash("sha256"),
                downloadUrl = string("downloadUrl"),
                signatureUrl = string("signatureUrl"),
                androidVersionCode = optionalLong("androidVersionCode"),
                androidMinSdk = optionalInt("androidMinSdk"),
                signingCertificateSha256 = optionalString("signingCertificateSha256"),
            )
        }
    }
}

data class AgentReleaseCatalog(
    val version: String?,
    val publishedAt: Instant?,
    val protocol: AgentReleaseProtocol?,
    val packages: List<AgentPackage>,
    val signingPublicKey: String?,
) {
    fun toJson(): JSONObject = JSONObject()
        .putNullable("version", version)
        .putNullable("publishedAt", publishedAt?.let(ProtocolDates::format))
        .putNullable("protocol", protocol?.toJson())
        .put("packages", array(packages.map { it.toJson() }))
        .putNullable("signingPublicKey", signingPublicKey)

    companion object {
        fun fromJson(json: JSONObject): AgentReleaseCatalog = json.read("AgentReleaseCatalog") {
            AgentReleaseCatalog(
                version = optionalString("version"),
                publishedAt = optionalInstant("publishedAt"),
                protocol = optionalDto("protocol", AgentReleaseProtocol::fromJson),
                packages = list("packages", AgentPackage::fromJson),
                signingPublicKey = optionalString("signingPublicKey"),
            )
        }
    }
}

data class UnlinkDeviceRequest(
    val revoke: Boolean,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("revoke", revoke)

    companion object {
        fun fromJson(json: JSONObject): UnlinkDeviceRequest = json.read("UnlinkDeviceRequest") {
            UnlinkDeviceRequest(
                revoke = boolean("revoke"),
            )
        }
    }
}

/** The body of `POST /api/uploads/{id}/finalize`: `200` with the outcome, `202` while the server is still at it. */
sealed interface UploadFinalizeResponse {
    fun toJson(): JSONObject

    data class Committed(val result: String, val versionId: String?) : UploadFinalizeResponse {
        override fun toJson(): JSONObject = JSONObject().put("result", result).putNullable("versionId", versionId)
    }

    data class Finalizing(val state: String) : UploadFinalizeResponse {
        override fun toJson(): JSONObject = JSONObject().put("state", state)
    }

    companion object {
        fun fromJson(json: JSONObject): UploadFinalizeResponse = json.read("UploadFinalizeResponse") {
            if (json.has("result")) Committed(string("result"), optionalString("versionId")) else Finalizing(string("state"))
        }
    }
}
