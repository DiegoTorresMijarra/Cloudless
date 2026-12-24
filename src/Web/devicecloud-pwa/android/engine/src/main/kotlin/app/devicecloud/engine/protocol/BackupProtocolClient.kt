package app.devicecloud.engine.protocol

import app.devicecloud.engine.http.HttpChannel
import app.devicecloud.engine.protocol.v1.CancelRunRequest
import app.devicecloud.engine.protocol.v1.ClosePlanRequest
import app.devicecloud.engine.protocol.v1.CompleteRunRequest
import app.devicecloud.engine.protocol.v1.DeletionSummary
import app.devicecloud.engine.protocol.v1.DeviceJobsResponse
import app.devicecloud.engine.protocol.v1.ManifestBatchRequest
import app.devicecloud.engine.protocol.v1.ManifestBatchResponse
import app.devicecloud.engine.protocol.v1.OpenRunRequest
import app.devicecloud.engine.protocol.v1.PendingUpload
import app.devicecloud.engine.protocol.v1.ProtocolInfo
import app.devicecloud.engine.protocol.v1.QuotaShortfall
import app.devicecloud.engine.protocol.v1.ReplanRequest
import app.devicecloud.engine.protocol.v1.ReplanResponse
import app.devicecloud.engine.protocol.v1.RunDto
import app.devicecloud.engine.protocol.v1.RunReport
import app.devicecloud.engine.protocol.v1.UploadStatus

/** A conditional read of the Jobs. */
sealed interface JobsResult {
    /** `304`: the copy of the caller is current. */
    data class NotModified(val etag: String?) : JobsResult

    data class Modified(val value: DeviceJobsResponse, val etag: String?) : JobsResult
}

/** What closing the plan of a Run led to (protocolo-backup.md §4.6). */
sealed interface ClosePlanOutcome {
    /** The server is still linking: repeat the same request in a few seconds. */
    data class Linking(val linked: Int, val remaining: Int) : ClosePlanOutcome

    data class Uploading(val pendingUploads: Int, val convertedToUpload: Int, val deletions: DeletionSummary?) : ClosePlanOutcome

    data class QuotaExceeded(val scopes: List<QuotaShortfall>) : ClosePlanOutcome

    /** The server does not hold everything the client says it sent. */
    data class Incomplete(val expected: ClosePlanRequest, val received: ClosePlanRequest) : ClosePlanOutcome
}

/**
 * The calls of the backup protocol, as `IBackupProtocolClient` of `DeviceCloud.Client`. The calls block. Error responses are
 * `ProtocolException` (see [failure]) and network failures `IOException`.
 */
interface BackupProtocolClient {
    fun getProtocol(): ProtocolInfo

    fun getJobs(etag: String?): JobsResult

    fun openRun(request: OpenRunRequest): RunDto

    fun getRun(runId: String): RunDto

    fun submitBatch(runId: String, batch: ManifestBatchRequest): ManifestBatchResponse

    fun closePlan(runId: String, request: ClosePlanRequest): ClosePlanOutcome

    /** Every pending upload, asking for a page when the previous one is consumed. */
    fun listPendingUploads(runId: String): Sequence<PendingUpload>

    fun replan(runId: String, request: ReplanRequest): ReplanResponse

    fun complete(runId: String, request: CompleteRunRequest): RunReport

    fun cancel(runId: String, request: CancelRunRequest)

    fun getUpload(uploadId: String): UploadStatus

    fun finalizeUpload(uploadId: String): UploadStatus
}

class HttpBackupProtocolClient(private val channel: HttpChannel) : BackupProtocolClient {
    override fun getProtocol(): ProtocolInfo = TODO()

    override fun getJobs(etag: String?): JobsResult = TODO()

    override fun openRun(request: OpenRunRequest): RunDto = TODO()

    override fun getRun(runId: String): RunDto = TODO()

    override fun submitBatch(runId: String, batch: ManifestBatchRequest): ManifestBatchResponse = TODO()

    override fun closePlan(runId: String, request: ClosePlanRequest): ClosePlanOutcome = TODO()

    override fun listPendingUploads(runId: String): Sequence<PendingUpload> = TODO()

    override fun replan(runId: String, request: ReplanRequest): ReplanResponse = TODO()

    override fun complete(runId: String, request: CompleteRunRequest): RunReport = TODO()

    override fun cancel(runId: String, request: CancelRunRequest): Unit = TODO()

    override fun getUpload(uploadId: String): UploadStatus = TODO()

    override fun finalizeUpload(uploadId: String): UploadStatus = TODO()
}
