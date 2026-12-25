package app.devicecloud.engine.tus

import app.devicecloud.engine.http.FakeServer
import app.devicecloud.engine.protocol.v1.ContentHash
import app.devicecloud.engine.protocol.v1.ProtocolDates
import java.io.ByteArrayOutputStream
import java.security.MessageDigest
import java.util.Base64
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.RecordedRequest
import okhttp3.mockwebserver.SocketPolicy
import org.json.JSONObject

fun hashOf(bytes: ByteArray): ContentHash = ContentHash.parse(
    "sha256:" + MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) },
)

fun content(size: Int) = ByteArray(size) { (it * 31 + it / 251).toByte() }

fun answer(code: Int, body: String = "", vararg headers: Pair<String, String>) =
    MockResponse().setResponseCode(code).setBody(body).also { r -> headers.forEach { r.addHeader(it.first, it.second) } }

fun problem(status: Int, code: String, vararg headers: Pair<String, String>) =
    answer(status, JSONObject().put("status", status).put("code", code).toString(), *headers)

fun dropped() = MockResponse().setSocketPolicy(SocketPolicy.DISCONNECT_AFTER_REQUEST)

/**
 * The part of the server the uploader talks to: one resource at a time, which checks offsets and the hash. A test overrides
 * single requests with [override]; null leaves the normal answer.
 */
class FakeTus(private val server: FakeServer) {
    val metadata = mutableListOf<Map<String, String>>()
    var stored = ByteArrayOutputStream()
    var resource: String? = null
    var length = 0L
    var expected = ""
    var state = "waiting"
    var override: (RecordedRequest) -> MockResponse? = { null }
    private var created = 0

    init {
        server.fallback = { override(it) ?: handle(it) }
    }

    val requests get() = synchronized(server.arrivals) { server.arrivals.toList() }.map { it.request }

    val methods get() = requests.map { it.method }

    /** `Upload-Offset` and size of every `PATCH`. */
    val patches get() = requests.filter { it.method == "PATCH" }.map { it.getHeader("Upload-Offset")!!.toLong() to it.bodySize }

    fun create(size: Long, sha256: String): String {
        resource = "/uploads/r${++created}"
        stored = ByteArrayOutputStream()
        length = size
        expected = sha256
        state = if (size == 0L) "committed" else "receiving"
        return resource!!
    }

    fun append(bytes: ByteArray) = stored.write(bytes)

    fun handle(request: RecordedRequest): MockResponse {
        val path = request.path!!
        return when {
            request.method == "POST" && path == "/uploads" -> {
                val fields = request.getHeader("Upload-Metadata")!!.split(",").associate {
                    val (key, value) = it.split(" ")
                    key to String(Base64.getDecoder().decode(value))
                }
                metadata += fields
                val location = create(request.getHeader("Upload-Length")!!.toLong(), fields.getValue("sha256"))
                answer(201, "", "Location" to location)
            }
            path.startsWith("/api/uploads/") -> status()
            path != resource -> answer(404)
            request.method == "HEAD" ->
                answer(200, "", "Upload-Offset" to stored.size().toString(), "Upload-Length" to length.toString())
            request.method == "PATCH" -> patch(request)
            request.method == "DELETE" -> {
                resource = null
                state = "ready"
                answer(204)
            }
            else -> answer(405)
        }
    }

    fun status(state: String = this.state, versionId: String = "v1"): MockResponse {
        val body = JSONObject().put("uploadId", "u1").put("state", state).put("offset", stored.size()).put("size", length)
        if (state == "committed") body.put("result", "created").put("versionId", versionId)
        return answer(200, body.toString())
    }

    private fun patch(request: RecordedRequest): MockResponse {
        if (request.getHeader("Upload-Offset")!!.toLong() != stored.size().toLong()) return answer(409)
        append(request.body.clone().readByteArray())
        if (stored.size().toLong() < length) return answer(204, "", "Upload-Offset" to stored.size().toString())
        if (hashOf(stored.toByteArray()).toString() != expected) {
            state = "hash_mismatch"
            return problem(460, "hash_mismatch")
        }
        state = "committed"
        return answer(204, "", "Upload-Offset" to stored.size().toString(), "DeviceCloud-Upload-Result" to "created")
    }
}

val MTIME = ProtocolDates.parse("2026-11-19T08:30:15.250Z")
