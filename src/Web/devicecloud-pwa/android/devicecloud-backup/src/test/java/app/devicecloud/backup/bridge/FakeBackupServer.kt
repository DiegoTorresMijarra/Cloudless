package app.devicecloud.backup.bridge

import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.AgentJobSource
import app.devicecloud.engine.protocol.v1.AgentSchedule
import app.devicecloud.engine.protocol.v1.DeleteMode
import app.devicecloud.engine.protocol.v1.ProtocolLimits
import app.devicecloud.engine.protocol.v1.ScheduleKind
import java.security.MessageDigest
import java.time.Instant
import java.util.Base64
import java.util.concurrent.CopyOnWriteArrayList
import okhttp3.mockwebserver.Dispatcher
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okhttp3.mockwebserver.RecordedRequest
import org.json.JSONArray
import org.json.JSONObject

/** The backup protocol with memory, as strict as the server: what does not fit is noted in [violations]. */
class FakeBackupServer(private val server: MockWebServer, private val deviceId: String) : Dispatcher() {
    class Run(val id: String, val jobId: String, val revision: Int) {
        var state = "planning"
        var batches = 0
        var entries = 0
        val pending = mutableMapOf<String, JSONObject>()
    }

    /** As the server: the open uploads a Device may have. */
    var maxOpenUploads = 8

    /** The deletions a closed plan leaves for the user to confirm. */
    var pendingConfirmation = 0

    /** The path of an upload whose resource has just been created. */
    var created: (String) -> Unit = {}

    val openUploads get() = resources.values.count { it.bytes.size < it.length }

    private class Resource(val sha256: String, val length: Long) {
        var bytes = ByteArray(0)
    }

    private val committed = mutableMapOf<String, Long>()

    var jobs = listOf<AgentJob>()

    /** Answers in place of the server; null leaves the normal answer. */
    var override: (RecordedRequest) -> MockResponse? = { null }

    val violations = CopyOnWriteArrayList<String>()
    val requests = CopyOnWriteArrayList<String>()
    val runs = CopyOnWriteArrayList<Run>()
    val completed = CopyOnWriteArrayList<String>()
    val uploaded = CopyOnWriteArrayList<String>()
    val issues = CopyOnWriteArrayList<String>()
    private val resources = mutableMapOf<String, Resource>()
    private var resourceNumber = 0

    fun job(
        id: String,
        vararg clientPaths: String,
        wifiOnly: Boolean = false,
        revision: Int = 1,
    ) = AgentJob(
        id, id, revision, true, "root", DeleteMode.KEEP,
        AgentSchedule(ScheduleKind.INTERVAL, 60, null, "Europe/Madrid", wifiOnly, false),
        clientPaths.mapIndexed { index, path -> AgentJobSource("source$index", path, null) }, null, false,
    )

    @Synchronized
    override fun dispatch(request: RecordedRequest): MockResponse {
        val path = request.requestUrl!!.encodedPath
        requests += "${request.method} $path"
        override(request)?.let { return it }
        return try {
            answer(request, path)
        } catch (e: Exception) {
            violation("${request.method} $path: $e")
        }
    }

    private fun answer(request: RecordedRequest, path: String): MockResponse {
        if (path == "/.well-known/openid-configuration") {
            return json(JSONObject().put("issuer", server.url("/").toString()))
        }
        if (path == "/connect/token") {
            return json(
                JSONObject().put("access_token", "access").put("refresh_token", "next").put("expires_in", 3600)
                    .put("token_type", "Bearer").put("device_id", deviceId)
                    .put("dc_owner_user_name", "lucia").put("dc_owner_display_name", "Lucia"),
            )
        }
        if (request.getHeader("Authorization") != "Bearer access") return violation("No token on $path")
        val run = RUN.matchEntire(path)?.let { match -> runs.first { it.id == match.groupValues[1] } }
        val action = RUN.matchEntire(path)?.groupValues?.get(2).orEmpty()
        return when {
            path == "/api/backup/protocol" -> protocol()
            path == "/api/backup/device/jobs" -> json(
                JSONObject().put("deviceId", deviceId).put("serverTime", Instant.now().toString())
                    .put("jobs", JSONArray(jobs.map { it.toJson() })).put("device", JSONObject.NULL),
            )
            // A server without published installers.
            path == "/api/agent-releases" -> json(
                JSONObject().put("version", JSONObject.NULL).put("publishedAt", JSONObject.NULL).put("protocol", JSONObject.NULL)
                    .put("packages", JSONArray()).put("signingPublicKey", JSONObject.NULL),
            )
            path == "/api/backup/runs" && request.method == "POST" -> open(body(request).getString("jobId"))
            run != null && action == "" -> json(dto(run))
            run != null && action == "/manifest" -> manifest(run, body(request))
            run != null && action == "/plan/close" -> close(run, body(request))
            run != null && action == "/uploads" ->
                json(JSONObject().put("items", JSONArray(run.pending.values.toList())).put("nextCursor", JSONObject.NULL))
            run != null && action == "/complete" -> complete(run, body(request))
            run != null && action == "/cancel" -> {
                run.state = "cancelled"
                MockResponse().setResponseCode(204)
            }
            path.startsWith("/api/uploads/") && request.method == "GET" -> status(path.removePrefix("/api/uploads/"))
            path == "/uploads" && request.method == "POST" -> create(request)
            path.startsWith("/uploads/") -> upload(request, path)
            else -> violation("Unknown request ${request.method} $path")
        }
    }

    private fun protocol() = json(
        JSONObject().put("current", 1).put("minimum", 1).put("supported", JSONArray().put(1)).put(
            "limits",
            ProtocolLimits(500, 1 shl 20, 100_000, 1024, 64, 1L shl 40, 16L shl 20, 2, 600, 3000, 60, 7, 60, 2).toJson(),
        ),
    )

    private fun open(jobId: String): MockResponse {
        val job = jobs.firstOrNull { it.id == jobId } ?: return problem(404, "job_not_found")
        val active = runs.firstOrNull { it.jobId == jobId && (it.state == "planning" || it.state == "uploading") }
        val run = active ?: Run("run${runs.size + 1}", jobId, job.revision).also { runs += it }
        return json(dto(run))
    }

    private fun dto(run: Run) = JSONObject()
        .put("id", run.id).put("jobId", run.jobId).put("state", run.state)
        .put("planPhase", if (run.state == "planning") "open" else JSONObject.NULL)
        .put("jobRevision", run.revision).put("startedAt", Instant.now().toString())
        .put("acceptedBatches", run.batches).put("acceptedEntries", run.entries)

    private fun manifest(run: Run, body: JSONObject): MockResponse {
        if (run.state != "planning") return violation("Manifest of ${run.id} in ${run.state}")
        val entries = body.getJSONArray("entries")
        val results = JSONArray()
        for (index in 0 until entries.length()) {
            val entry = entries.getJSONObject(index)
            val number = "${run.id}-${run.entries + index}"
            run.pending["u$number"] = JSONObject()
                .put("entryId", "e$number").put("uploadId", "u$number")
                .put("source", entry.getString("source")).put("path", entry.getString("path"))
                .put("size", entry.getLong("size")).put("sha256", entry.getString("sha256"))
            results.put(
                JSONObject().put("index", index).put("entryId", "e$number").put("result", "upload")
                    .put("uploadId", "u$number"),
            )
        }
        run.batches++
        run.entries += entries.length()
        return json(
            JSONObject().put("batchId", body.getString("batchId")).put("entries", results).put("deletions", JSONArray()),
        )
    }

    private fun close(run: Run, body: JSONObject): MockResponse {
        if (body.getInt("batchCount") != run.batches || body.getInt("entryCount") != run.entries) {
            return violation("Close of ${run.id} does not match: $body")
        }
        run.state = "uploading"
        return json(
            JSONObject().put("phase", "uploading").put("pendingUploads", run.pending.size).put("convertedToUpload", 0)
                .put("deletions", JSONObject().put("trashed", 0).put("pendingConfirmation", pendingConfirmation).put("notFound", 0)),
        )
    }

    private fun create(request: RecordedRequest): MockResponse {
        val metadata = request.getHeader("Upload-Metadata")!!.split(",").associate {
            val (key, value) = it.split(" ")
            key to String(Base64.getDecoder().decode(value))
        }
        if (openUploads >= maxOpenUploads) return problem(429, "too_many_open_uploads")
        val location = "/uploads/r${++resourceNumber}"
        resources[location] = Resource(metadata.getValue("sha256"), request.getHeader("Upload-Length")!!.toLong())
        runs.firstNotNullOfOrNull { it.pending[metadata["uploadId"]] }?.let { created(it.getString("path")) }
        return MockResponse().setResponseCode(201).setHeader("Location", location)
    }

    private fun upload(request: RecordedRequest, path: String): MockResponse {
        val resource = resources[path] ?: return problem(404, "upload_not_found")
        if (request.method == "DELETE") {
            resources.remove(path)
            // Given up: the run completes without it.
            runs.forEach { run -> run.pending.values.removeIf { it.getString("sha256") == resource.sha256 } }
            return MockResponse().setResponseCode(204)
        }
        if (request.method == "HEAD") {
            return MockResponse().setHeader("Upload-Offset", resource.bytes.size).setHeader("Upload-Length", resource.length)
        }
        if (request.getHeader("Upload-Offset")!!.toLong() != resource.bytes.size.toLong()) {
            return violation("Wrong offset on $path")
        }
        resource.bytes += request.body.clone().readByteArray()
        val answer = MockResponse().setResponseCode(204).setHeader("Upload-Offset", resource.bytes.size)
        if (resource.bytes.size.toLong() < resource.length) return answer
        val hash = MessageDigest.getInstance("SHA-256").digest(resource.bytes).joinToString("") { "%02x".format(it) }
        if (!resource.sha256.endsWith(hash)) return violation("Wrong content on $path")
        runs.forEach { run ->
            run.pending.values.firstOrNull { it.getString("sha256") == resource.sha256 }?.let {
                run.pending.remove(it.getString("uploadId"))
                committed[it.getString("uploadId")] = resource.length
                uploaded += it.getString("path")
            }
        }
        return answer.setHeader("DeviceCloud-Upload-Result", "created")
    }

    /** Asked by a client that lost the answer to the last chunk of an upload. */
    private fun status(uploadId: String): MockResponse {
        val size = committed[uploadId] ?: return violation("Status of the unfinished upload $uploadId")
        return json(
            JSONObject().put("uploadId", uploadId).put("state", "committed").put("offset", size).put("size", size)
                .put("result", "created"),
        )
    }

    private fun complete(run: Run, body: JSONObject): MockResponse {
        if (run.state != "uploading" || run.pending.isNotEmpty()) {
            return violation("Complete of ${run.id} in ${run.state} with ${run.pending.size} pending")
        }
        val reported = body.getJSONArray("clientIssues")
        for (index in 0 until reported.length()) issues += reported.getJSONObject(index).getString("code")
        run.state = "completed"
        completed += run.jobId
        val stats = JSONObject().put("errorsByCode", JSONObject()).put("warningsByCode", JSONObject())
        listOf(
            "seen", "unchanged", "linked", "uploaded", "uploadedBytes", "linkedBytes", "deleted", "deletionPending",
            "deletionNotFound", "skippedChanging", "notUploaded", "lateCommits",
        ).forEach { stats.put(it, 0) }
        return json(
            JSONObject().put("runId", run.id).put("state", "completed").put("stats", stats).put("issues", JSONArray()),
        )
    }

    private fun body(request: RecordedRequest) = JSONObject(request.body.clone().readUtf8())

    private fun json(body: JSONObject) = MockResponse().setBody(body.toString())

    fun problem(status: Int, code: String): MockResponse =
        MockResponse().setResponseCode(status).setHeader("Content-Type", "application/problem+json")
            .setBody(JSONObject().put("status", status).put("code", code).toString())

    private fun violation(what: String): MockResponse {
        violations += what
        return problem(400, "invalid_request")
    }

    private companion object {
        val RUN = Regex("/api/backup/runs/([^/]+)(/.*)?")
    }
}
