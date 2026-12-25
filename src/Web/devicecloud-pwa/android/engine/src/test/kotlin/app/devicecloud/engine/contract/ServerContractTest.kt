package app.devicecloud.engine.contract

import app.devicecloud.engine.http.AgentIdentity
import app.devicecloud.engine.http.HttpChannel
import app.devicecloud.engine.http.ServerAddresses
import app.devicecloud.engine.http.SessionTokens
import app.devicecloud.engine.platform.StopController
import app.devicecloud.engine.protocol.ClosePlanOutcome
import app.devicecloud.engine.protocol.HttpBackupProtocolClient
import app.devicecloud.engine.protocol.JobsResult
import app.devicecloud.engine.protocol.v1.CancelRunRequest
import app.devicecloud.engine.protocol.v1.ClosePlanRequest
import app.devicecloud.engine.protocol.v1.CompleteRunRequest
import app.devicecloud.engine.protocol.v1.ContentHash
import app.devicecloud.engine.protocol.v1.FileEntryResults
import app.devicecloud.engine.protocol.v1.ManifestBatchRequest
import app.devicecloud.engine.protocol.v1.ManifestFileEntry
import app.devicecloud.engine.protocol.v1.OpenRunRequest
import app.devicecloud.engine.protocol.v1.ProtocolDates
import app.devicecloud.engine.protocol.v1.ProtocolHeaders
import app.devicecloud.engine.protocol.v1.ProtocolVersion
import app.devicecloud.engine.protocol.v1.RunState
import app.devicecloud.engine.protocol.v1.RunTrigger
import app.devicecloud.engine.protocol.v1.TusMetadataKeys
import app.devicecloud.engine.tus.TusUploader
import app.devicecloud.engine.tus.UploadOutcome
import app.devicecloud.engine.tus.UploadRequest
import app.devicecloud.engine.tus.UploadResult
import app.devicecloud.engine.tus.UploadSource
import java.io.ByteArrayInputStream
import java.security.MessageDigest
import java.time.Instant
import java.util.UUID
import kotlin.random.Random
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import okio.ByteString.Companion.encodeUtf8
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test

private const val SIZE = 300_000
private const val CHUNK = 128 * 1024L
private val MTIME: Instant = Instant.parse("2026-07-20T10:00:00Z")
private val OFFSET_TYPE = "application/offset+octet-stream".toMediaType()

/**
 * The client against the real server: the backup protocol, the cases of `TusServerContract` (tests/Contracts/Tus) that the
 * uploader relies on, and those of `TusUploaderContract`.
 */
class ServerContractTest {
    private val channel = channel(RealServer.session)
    private val protocol = HttpBackupProtocolClient(channel)
    private val raw = OkHttpClient()
    private val runs = mutableListOf<String>()

    /** A file of an open Run that the server asked to upload. */
    private class Planned(val request: UploadRequest, val content: ByteArray, val jobId: String)

    @After
    fun cancelOpenRuns() {
        runs.forEach { runCatching { protocol.cancel(it, CancelRunRequest(failed = false, reason = null)) } }
    }

    @Test
    fun `A Run goes from the Jobs to its report and the next one finds nothing to upload`() {
        assertTrue(ProtocolVersion.CURRENT in protocol.getProtocol().supported)
        val planned = plan()

        val jobs = protocol.getJobs(null) as JobsResult.Modified
        assertTrue(jobs.value.jobs.any { it.id == planned.jobId })
        assertTrue(protocol.getJobs(jobs.etag) is JobsResult.NotModified)

        assertEquals(UploadResult.CREATED, confirmed(uploader().upload(planned.request, source(planned.content))).result)
        val report = protocol.complete(planned.request.runId, CompleteRunRequest(emptyList()))
        assertEquals(RunState.COMPLETED, report.state)

        val again = open(planned.jobId)
        val result = protocol.submitBatch(again, batch(planned.request.nodePath.substringBefore('/'), planned.content)).entries.single()
        assertEquals(FileEntryResults.UNCHANGED, result.result)
    }

    @Test
    fun `The server advertises the tus capabilities`() {
        tus("OPTIONS", "uploads").use { response ->
            assertTrue(response.code == 204 || response.code == 200)
            assertEquals("1.0.0", response.header("Tus-Version"))
            val extensions = response.header("Tus-Extension")!!.split(",").map(String::trim)
            assertTrue(extensions.containsAll(listOf("creation", "creation-with-upload", "expiration", "termination")))
            assertTrue(response.header("Tus-Max-Size")!!.toLong() > 0)
        }
    }

    @Test
    fun `A created resource answers its offset and length`() {
        val (location, _) = create()

        tus("HEAD", location).use { response ->
            assertTrue(response.code == 200 || response.code == 204)
            assertEquals("0", response.header("Upload-Offset"))
            assertEquals("$SIZE", response.header("Upload-Length"))
            assertEquals("1.0.0", response.header("Tus-Resumable"))
            assertEquals("no-store", response.header("Cache-Control"))
        }
    }

    @Test
    fun `A PATCH at the offset advances it and one elsewhere is refused`() {
        val (location, planned) = create()

        patch(location, planned.content, 0, 100_000).use { response ->
            assertEquals(204, response.code)
            assertEquals("100000", response.header("Upload-Offset"))
            assertNotNull(response.header("Upload-Expires"))
        }
        patch(location, planned.content, 5, 10).use { assertEquals(409, it.code) }
        assertEquals("100000", tus("HEAD", location).use { it.header("Upload-Offset") })
    }

    @Test
    fun `A resumed upload completes from the reported offset`() {
        val (location, planned) = create()
        patch(location, planned.content, 0, 100_000).close()

        val offset = tus("HEAD", location).use { it.header("Upload-Offset")!!.toInt() }
        patch(location, planned.content, offset, SIZE - offset).use { assertTrue(it.isSuccessful) }

        tus("HEAD", location).use { response ->
            assertTrue(response.code == 410 || response.header("Upload-Offset") == "$SIZE")
        }
    }

    @Test
    fun `A deleted resource is gone`() {
        val (location, _) = create()

        tus("DELETE", location).use { assertEquals(204, it.code) }
        tus("HEAD", location).use { assertEquals(404, it.code) }
    }

    @Test
    fun `Another tus version is refused without touching the resource`() {
        val (location, planned) = create()

        patch(location, planned.content, 0, 10, version = "0.2.0").use { response ->
            assertEquals(412, response.code)
            assertEquals("1.0.0", response.header("Tus-Version"))
        }
        assertEquals("0", tus("HEAD", location).use { it.header("Upload-Offset") })
    }

    @Test
    fun `The uploader confirms a file sent in several chunks`() {
        val planned = plan()
        val opened = mutableListOf<Long>()

        val outcome = uploader().upload(planned.request, source(planned.content, opened))

        assertEquals(UploadResult.CREATED, confirmed(outcome).result)
        // The first one only checks that the file can be opened, before the upload is created.
        assertEquals(listOf(0L, 0L, CHUNK, 2 * CHUNK), opened)
        val status = protocol.getUpload(planned.request.uploadId)
        assertEquals("committed", status.state)
        // Repeating it after a lost answer creates nothing new.
        assertEquals(status.versionId, protocol.finalizeUpload(planned.request.uploadId).versionId)
        assertEquals(status.versionId, confirmed(uploader().upload(planned.request, source(planned.content))).versionId)
    }

    @Test
    fun `The uploader resumes a stopped upload where the server says`() {
        val planned = plan()
        val stop = StopController()
        var location: String? = null
        val stopping = UploadSource { offset ->
            if (offset > 0) stop.stop()
            stream(planned.content, offset)
        }
        assertEquals(UploadOutcome.Stopped, uploader().upload(planned.request, stopping, stop) { location = it })
        val opened = mutableListOf<Long>()

        val outcome = uploader().upload(planned.request.copy(location = location), source(planned.content, opened))

        assertEquals(UploadResult.CREATED, confirmed(outcome).result)
        assertEquals(CHUNK, opened.first())
    }

    @Test
    fun `A token that expires in the middle of an upload is renewed and the upload finishes`() {
        val planned = plan()
        var expired = false
        val session = object : SessionTokens {
            override fun accessToken(): String = if (expired) "expired" else RealServer.session.accessToken()

            override fun refreshAccessToken(rejected: String): String? {
                expired = false
                return RealServer.session.refreshAccessToken(RealServer.session.accessToken())
            }
        }
        var expiries = 0
        val source = UploadSource { offset ->
            // Once: the chunk is opened again after the 401.
            if (offset == CHUNK && expiries++ == 0) expired = true
            stream(planned.content, offset)
        }

        val outcome = TusUploader(channel(session), chunkMaxBytes = CHUNK).upload(planned.request, source)

        assertEquals(UploadResult.CREATED, confirmed(outcome).result)
        assertTrue("$expiries", expiries > 1)
    }

    @Test
    fun `A file that changed during the upload is rejected by the hash`() {
        val planned = plan()
        val changed = planned.content.copyOf().also { it[SIZE - 1] = (it[SIZE - 1] + 1).toByte() }
        val source = UploadSource { offset -> stream(if (offset == 0L) planned.content else changed, offset) }

        assertEquals(UploadOutcome.HashMismatch, uploader().upload(planned.request, source))
        assertEquals("hash_mismatch", protocol.getUpload(planned.request.uploadId).state)
    }

    private fun channel(session: SessionTokens) =
        HttpChannel(ServerAddresses(RealServer.url, allowLoopbackHttp = true), AgentIdentity("0.1.0", "x86_64"), session)

    private fun uploader() = TusUploader(channel, chunkMaxBytes = CHUNK)

    private fun confirmed(outcome: UploadOutcome): UploadOutcome.Confirmed {
        assertTrue("$outcome", outcome is UploadOutcome.Confirmed)
        return outcome as UploadOutcome.Confirmed
    }

    private fun stream(content: ByteArray, offset: Long) =
        ByteArrayInputStream(content, offset.toInt(), content.size - offset.toInt())

    private fun source(content: ByteArray, opened: MutableList<Long> = mutableListOf()) = UploadSource { offset ->
        opened += offset
        stream(content, offset)
    }

    private fun open(jobId: String): String =
        protocol.openRun(OpenRunRequest(jobId, RunTrigger.MANUAL)).id.also { runs += it }

    private fun batch(source: String, content: ByteArray): ManifestBatchRequest {
        val digest = MessageDigest.getInstance("SHA-256").digest(content)
        val hash = ContentHash.parse(ContentHash.PREFIX + digest.joinToString("") { "%02x".format(it) })
        val entry = ManifestFileEntry(source, "file.bin", content.size.toLong(), MTIME, hash)
        return ManifestBatchRequest(UUID.randomUUID().toString(), listOf(entry), emptyList())
    }

    private fun plan(): Planned {
        val sourceName = "docs-${UUID.randomUUID()}"
        val jobId = RealServer.createJob("contract-$sourceName", sourceName)
        val runId = open(jobId)
        // New bytes every time: known content would be linked instead of uploaded.
        val content = Random.nextBytes(SIZE)
        val batch = batch(sourceName, content)
        assertEquals(FileEntryResults.UPLOAD, protocol.submitBatch(runId, batch).entries.single().result)
        val close = ClosePlanRequest(batchCount = 1, entryCount = 1, deletionCount = 0)
        var closed = protocol.closePlan(runId, close)
        while (closed is ClosePlanOutcome.Linking) closed = protocol.closePlan(runId, close)
        assertTrue("$closed", closed is ClosePlanOutcome.Uploading)
        val pending = protocol.listPendingUploads(runId).single()
        val request = UploadRequest(
            uploadId = pending.uploadId,
            runId = runId,
            nodePath = "${pending.source}/${pending.path}",
            sha256 = pending.sha256,
            size = pending.size,
            mtime = MTIME,
            maxPatchBytes = protocol.getProtocol().limits.maxPatchBytes,
        )
        return Planned(request, content, jobId)
    }

    /** A tus resource created by hand, for the cases that speak tus directly. */
    private fun create(): Pair<String, Planned> {
        val planned = plan()
        val request = planned.request
        val metadata = listOf(
            TusMetadataKeys.UPLOAD_ID to request.uploadId,
            TusMetadataKeys.RUN_ID to request.runId,
            TusMetadataKeys.NODE_PATH to request.nodePath,
            TusMetadataKeys.SHA256 to request.sha256.toString(),
            TusMetadataKeys.SIZE to "$SIZE",
            TusMetadataKeys.MTIME to ProtocolDates.format(request.mtime),
        ).joinToString(",") { (key, value) -> "$key ${value.encodeUtf8().base64()}" }
        val created = tus("POST", "uploads", headers = mapOf("Upload-Length" to "$SIZE", "Upload-Metadata" to metadata))
        val location = created.use {
            assertEquals(201, it.code)
            it.request.url.resolve(it.header("Location")!!)!!.encodedPath.removePrefix("/")
        }
        return location to planned
    }

    private fun patch(route: String, content: ByteArray, offset: Int, length: Int, version: String = "1.0.0"): Response =
        tus("PATCH", route, content.copyOfRange(offset, offset + length), mapOf("Upload-Offset" to "$offset"), version)

    private fun tus(
        method: String,
        route: String,
        body: ByteArray? = null,
        headers: Map<String, String> = emptyMap(),
        version: String = "1.0.0",
    ): Response {
        val request = Request.Builder()
            .url(channel.url(route))
            .method(method, body?.toRequestBody(OFFSET_TYPE) ?: ByteArray(0).toRequestBody().takeIf { method == "POST" })
            .header("Authorization", "Bearer ${RealServer.session.accessToken()}")
            .header("Tus-Resumable", version)
            .header(ProtocolHeaders.PROTOCOL, "${ProtocolVersion.CURRENT}")
        headers.forEach { (name, value) -> request.header(name, value) }
        return raw.newCall(request.build()).execute()
    }
}
