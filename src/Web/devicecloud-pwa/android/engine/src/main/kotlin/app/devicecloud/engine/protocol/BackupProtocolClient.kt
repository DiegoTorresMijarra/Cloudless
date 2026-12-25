package app.devicecloud.engine.protocol

import app.devicecloud.engine.http.SingleAttempt
import java.util.concurrent.TimeUnit
import kotlin.time.Duration
import kotlin.time.Duration.Companion.seconds
import app.devicecloud.engine.http.HttpChannel
import app.devicecloud.engine.protocol.v1.CancelRunRequest
import app.devicecloud.engine.protocol.v1.ClosePlanRequest
import app.devicecloud.engine.protocol.v1.ClosePlanResponse
import app.devicecloud.engine.protocol.v1.CompleteRunRequest
import app.devicecloud.engine.protocol.v1.DeletionSummary
import app.devicecloud.engine.protocol.v1.DeviceJobsResponse
import app.devicecloud.engine.protocol.v1.ManifestBatchRequest
import app.devicecloud.engine.protocol.v1.ManifestBatchResponse
import app.devicecloud.engine.protocol.v1.OpenRunRequest
import app.devicecloud.engine.protocol.v1.PendingUpload
import app.devicecloud.engine.protocol.v1.PendingUploadsResponse
import app.devicecloud.engine.protocol.v1.ProtocolException
import app.devicecloud.engine.protocol.v1.ProtocolInfo
import app.devicecloud.engine.protocol.v1.QuotaShortfall
import app.devicecloud.engine.protocol.v1.ReplanRequest
import app.devicecloud.engine.protocol.v1.ReplanResponse
import app.devicecloud.engine.protocol.v1.RunDto
import app.devicecloud.engine.protocol.v1.RunReport
import app.devicecloud.engine.protocol.v1.UploadStatus
import okhttp3.HttpUrl
import okhttp3.Request
import org.json.JSONObject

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

class HttpBackupProtocolClient(
    private val channel: HttpChannel,
    private val jobsTimeout: Duration = 30.seconds,
) : BackupProtocolClient {
    override fun getProtocol(): ProtocolInfo = channel.get(url("protocol")).read(ProtocolInfo::fromJson)

    override fun getJobs(etag: String?): JobsResult {
        // One short attempt: the tick holds its lock meanwhile and WorkManager repeats it later.
        val request = Request.Builder().url(url("device", "jobs")).tag(SingleAttempt::class.java, SingleAttempt)
        etag?.let { request.header("If-None-Match", it) }
        val call = channel.client.newCall(request.build())
        call.timeout().timeout(jobsTimeout.inWholeMilliseconds, TimeUnit.MILLISECONDS)
        return call.execute().use { response ->
            if (response.code == 304) {
                JobsResult.NotModified(response.header("ETag") ?: etag)
            } else {
                JobsResult.Modified(response.read(DeviceJobsResponse::fromJson), response.header("ETag"))
            }
        }
    }

    override fun openRun(request: OpenRunRequest): RunDto = channel.post(url("runs"), request.toJson()).read(RunDto::fromJson)

    override fun getRun(runId: String): RunDto = channel.get(url("runs", runId)).read(RunDto::fromJson)

    override fun submitBatch(runId: String, batch: ManifestBatchRequest): ManifestBatchResponse =
        channel.post(url("runs", runId, "manifest"), batch.toJson()).read(ManifestBatchResponse::fromJson)

    override fun closePlan(runId: String, request: ClosePlanRequest): ClosePlanOutcome {
        val closed = try {
            channel.post(url("runs", runId, "plan", "close"), request.toJson()).read(ClosePlanResponse::fromJson)
        } catch (e: ProtocolException) {
            return refusedPlan(e) ?: throw e
        }
        return when (closed.phase) {
            "linking" -> ClosePlanOutcome.Linking(closed.linked ?: 0, closed.remaining ?: 0)
            "uploading" -> ClosePlanOutcome.Uploading(closed.pendingUploads ?: 0, closed.convertedToUpload ?: 0, closed.deletions)
            else -> throw brokenContract("The server answered an unknown plan phase: ${closed.phase}")
        }
    }

    /** The refusals of a close that are outcomes of it, not failures. */
    private fun refusedPlan(error: ProtocolException): ClosePlanOutcome? {
        val problem = error.problem ?: return null
        return when (error.failure) {
            ProtocolFailure.QUOTA_EXCEEDED -> {
                val scopes = problem.optJSONArray("scopes") ?: return null
                ClosePlanOutcome.QuotaExceeded(List(scopes.length()) { QuotaShortfall.fromJson(scopes.getJSONObject(it)) })
            }
            ProtocolFailure.PLAN_INCOMPLETE -> ClosePlanOutcome.Incomplete(
                ClosePlanRequest.fromJson(problem.optJSONObject("expected") ?: return null),
                ClosePlanRequest.fromJson(problem.optJSONObject("received") ?: return null),
            )
            else -> null
        }
    }

    override fun listPendingUploads(runId: String): Sequence<PendingUpload> = sequence {
        var cursor: String? = null
        do {
            val url = url("runs", runId, "uploads").newBuilder()
            cursor?.let { url.addQueryParameter("cursor", it) }
            val page = channel.get(url.build()).read(PendingUploadsResponse::fromJson)
            yieldAll(page.items)
            cursor = page.nextCursor
        } while (cursor != null)
    }

    override fun replan(runId: String, request: ReplanRequest): ReplanResponse =
        channel.post(url("runs", runId, "replans"), request.toJson()).read(ReplanResponse::fromJson)

    override fun complete(runId: String, request: CompleteRunRequest): RunReport =
        channel.post(url("runs", runId, "complete"), request.toJson()).read(RunReport::fromJson)

    override fun cancel(runId: String, request: CancelRunRequest) {
        channel.post(url("runs", runId, "cancel"), request.toJson()).close()
    }

    override fun getUpload(uploadId: String): UploadStatus = channel.get(upload(uploadId)).read(UploadStatus::fromJson)

    override fun finalizeUpload(uploadId: String): UploadStatus {
        channel.post(upload(uploadId, "finalize"), null).close()
        // The answer of finalize is partial (200 result or 202 state): the status has all of it.
        return getUpload(uploadId)
    }

    private fun url(vararg segments: String): HttpUrl = channel.url("api/backup").with(segments)

    private fun upload(vararg segments: String): HttpUrl = channel.url("api/uploads").with(segments)

    private fun HttpUrl.with(segments: Array<out String>): HttpUrl =
        newBuilder().also { builder -> segments.forEach { builder.addPathSegment(it) } }.build()
}
