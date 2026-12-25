package app.devicecloud.engine.tus

import java.io.EOFException
import java.io.FileNotFoundException
import org.junit.Assert.assertNull
import app.devicecloud.engine.run.RunStuck
import app.devicecloud.engine.http.ChannelClock
import app.devicecloud.engine.http.ChannelHarness
import app.devicecloud.engine.platform.StopController
import app.devicecloud.engine.platform.StopSignal
import app.devicecloud.engine.protocol.ProtocolFailure
import app.devicecloud.engine.protocol.failure
import app.devicecloud.engine.protocol.v1.ProtocolException
import java.io.ByteArrayInputStream
import java.io.IOException
import java.io.InputStream
import java.time.Instant
import kotlin.time.Duration
import kotlin.time.Duration.Companion.seconds
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

private const val KIB = 1024
private const val MIB = 1024 * 1024

class TusUploaderTest {
    @get:Rule
    val harness = ChannelHarness()

    private val tus by lazy { FakeTus(harness.server) }
    private val locations = mutableListOf<String>()

    private fun uploader(
        chunk: Long = TusUploader.CHUNK_MAX_BYTES,
        limiter: BandwidthLimiter = BandwidthLimiter(null, harness.clock),
        clock: ChannelClock = harness.clock,
    ) = TusUploader(harness.channel, limiter, chunk, clock)

    private fun request(bytes: ByteArray, location: String? = null, maxPatchBytes: Long = 32L * MIB) =
        UploadRequest("u1", "run-1", "DCIM/fotos/año 1.jpg", hashOf(bytes), bytes.size.toLong(), MTIME, maxPatchBytes, location)

    private fun sourceOf(bytes: ByteArray) = UploadSource { offset ->
        ByteArrayInputStream(bytes, offset.toInt(), bytes.size - offset.toInt())
    }

    private fun TusUploader.run(
        bytes: ByteArray,
        request: UploadRequest = request(bytes),
        source: UploadSource = sourceOf(bytes),
        stop: StopSignal = StopController(),
    ): UploadOutcome = try {
        upload(request, source, stop) { locations += it }
    } catch (e: Throwable) {
        throw AssertionError("The upload failed: $e", e)
    }

    private inline fun <reified T : Throwable> TusUploader.failureOf(
        bytes: ByteArray,
        request: UploadRequest = request(bytes),
        source: UploadSource = sourceOf(bytes),
    ): T {
        val outcome = runCatching { upload(request, source) }
        return outcome.exceptionOrNull() as? T
            ?: throw AssertionError("Expected ${T::class.simpleName}, got ${outcome.exceptionOrNull() ?: outcome.getOrNull()}")
    }

    @Test
    fun `20 MiB go in three patches and the last one says created`() {
        val bytes = content(20 * MIB)
        tus

        val outcome = uploader().run(bytes)

        assertEquals(UploadOutcome.Confirmed(UploadResult.CREATED), outcome)
        assertEquals(listOf("POST", "PATCH", "PATCH", "PATCH"), tus.methods)
        assertEquals(listOf(0L to 8L * MIB, 8L * MIB to 8L * MIB, 16L * MIB to 4L * MIB), tus.patches)
        assertArrayEquals(bytes, tus.stored.toByteArray())
        assertEquals(listOf("uploads/r1"), locations)
    }

    @Test
    fun `the resource is created with the six fields of the protocol`() {
        val bytes = content(100)
        tus

        uploader().run(bytes)

        val create = tus.requests.first()
        assertEquals("1.0.0", create.getHeader("Tus-Resumable"))
        assertEquals("1", create.getHeader("DeviceCloud-Protocol"))
        assertEquals("100", create.getHeader("Upload-Length"))
        assertTrue(create.getHeader("Upload-Metadata")!!.none { it == '\n' || it == '\r' })
        assertEquals(
            mapOf(
                "uploadId" to "u1",
                "runId" to "run-1",
                "nodePath" to "DCIM/fotos/año 1.jpg",
                "sha256" to hashOf(bytes).toString(),
                "size" to "100",
                "mtime" to "2026-11-19T08:30:15.250Z",
            ),
            tus.metadata.single(),
        )
        assertEquals("application/offset+octet-stream", tus.requests[1].getHeader("Content-Type"))
    }

    @Test
    fun `after a cut it asks the offset and does not send confirmed bytes again`() {
        val bytes = content(20 * MIB)
        var patches = 0
        tus.override = { if (it.method == "PATCH" && ++patches == 2) dropped() else null }

        val outcome = uploader().run(bytes)

        assertEquals(UploadOutcome.Confirmed(UploadResult.CREATED), outcome)
        assertEquals(listOf("POST", "PATCH", "PATCH", "HEAD", "PATCH", "PATCH"), tus.methods)
        assertEquals(listOf(0L, 8L * MIB, 8L * MIB, 16L * MIB), tus.patches.map { it.first })
        assertArrayEquals(bytes, tus.stored.toByteArray())
    }

    @Test
    fun `a file that changed after its hash ends in HashMismatch`() {
        val hashed = content(600 * KIB)
        val changed = hashed.copyOf().also { it[500 * KIB]++ }
        tus

        val outcome = uploader(chunk = 256L * KIB).run(hashed, source = sourceOf(changed))

        assertEquals(UploadOutcome.HashMismatch, outcome)
        assertEquals(3, tus.patches.size)
    }

    @Test
    fun `a file that became shorter is never completed`() {
        val hashed = content(600 * KIB)
        tus

        val failure = uploader(chunk = 256L * KIB).failureOf<UploadSourceException>(hashed, source = sourceOf(hashed.copyOf(300 * KIB)))

        assertTrue(failure.message!!.contains("shorter"))
        assertTrue("a file that shrank", failure.shrunk)
        assertEquals("receiving", tus.state)
        assertTrue(tus.stored.size() <= 256 * KIB)
        assertTrue("nothing is retried", tus.methods.count { it == "PATCH" } == 2 || tus.methods.count { it == "PATCH" } == 1)
    }

    @Test
    fun `a file shorter than what was already sent is changing`() {
        tus

        val failure = uploader().failureOf<UploadSourceException>(content(100), source = { throw EOFException("shorter") })

        assertTrue("a file that shrank", failure.shrunk)
    }

    @Test
    fun `a file that cannot be opened is not retried`() {
        tus

        uploader().failureOf<UploadSourceException>(content(100), source = { throw IOException("gone") })

        assertEquals(0, tus.methods.count { it == "POST" })
        assertTrue(harness.clock.sleeps.isEmpty())
    }

    @Test
    fun `an expired resource is created again with the same uploadId and sent from the start`() {
        val bytes = content(600 * KIB)
        tus

        val outcome = uploader(chunk = 256L * KIB).run(bytes, request = request(bytes, location = "uploads/expired"))

        assertEquals(UploadOutcome.Confirmed(UploadResult.CREATED), outcome)
        assertEquals(listOf("HEAD", "POST", "PATCH", "PATCH", "PATCH"), tus.methods)
        assertEquals("u1", tus.metadata.single()["uploadId"])
        assertEquals(0L, tus.patches.first().first)
        assertEquals(listOf("uploads/r1"), locations)
    }

    @Test
    fun `a denied finalization is not retried`() {
        for ((status, code) in listOf(403 to "node_action_denied", 507 to "quota_exceeded", 409 to "name_conflict", 409 to "node_in_trash")) {
            tus.override = { if (it.method == "PATCH") problem(status, code) else null }
            val before = tus.requests.size

            val outcome = uploader().run(content(100))

            assertEquals(code, (outcome as? UploadOutcome.Denied)?.error?.code)
            assertEquals(listOf("POST", "PATCH"), tus.methods.drop(before))
        }
    }

    @Test
    fun `a stop in the middle of a chunk cancels the patch and the next attempt starts with HEAD`() {
        val bytes = content(2 * MIB)
        val stop = StopController()
        tus
        val source = UploadSource { offset ->
            object : ByteArrayInputStream(bytes, offset.toInt(), bytes.size - offset.toInt()) {
                private var reads = 0

                override fun read(b: ByteArray, off: Int, len: Int): Int {
                    if (++reads == 4) stop.stop()
                    return super.read(b, off, len)
                }
            }
        }

        val first = uploader().run(bytes, source = source, stop = stop)

        assertEquals(UploadOutcome.Stopped, first)
        assertEquals("receiving", tus.state)
        val before = tus.requests.size
        val second = uploader().run(bytes, request = request(bytes, location = locations.single()))
        assertEquals(UploadOutcome.Confirmed(UploadResult.CREATED), second)
        assertEquals(listOf("HEAD", "PATCH"), tus.methods.drop(before).dropWhile { it != "HEAD" })
        assertArrayEquals(bytes, tus.stored.toByteArray())
    }

    @Test(timeout = 20_000)
    fun `a stop while waiting for the answer cancels the request at once`() {
        val stop = StopController()
        tus.override = {
            if (it.method == "PATCH") {
                stop.stop()
                okhttp3.mockwebserver.MockResponse().setSocketPolicy(okhttp3.mockwebserver.SocketPolicy.NO_RESPONSE)
            } else {
                null
            }
        }

        val outcome = uploader().run(content(100), stop = stop)

        assertEquals(UploadOutcome.Stopped, outcome)
        assertEquals(listOf("POST", "PATCH"), tus.methods)
    }

    @Test
    fun `10 MiB at 1 MiB per second take at least 9 seconds`() {
        val bytes = content(10 * MIB)
        tus

        val outcome = uploader(limiter = BandwidthLimiter(MIB.toLong(), harness.clock)).run(bytes)

        assertEquals(UploadOutcome.Confirmed(UploadResult.CREATED), outcome)
        assertTrue("took ${harness.clock.time}", harness.clock.time >= 9.seconds)
        assertTrue("took ${harness.clock.time}", harness.clock.time < 12.seconds)
    }

    @Test
    fun `a stop cuts the wait of the bandwidth limit`() {
        val stop = StopController()
        val waits = mutableListOf<Duration>()
        val clock = object : ChannelClock {
            override fun elapsed() = Duration.ZERO
            override fun now(): Instant = Instant.EPOCH
            override fun sleep(duration: Duration, isCancelled: () -> Boolean) {
                waits += duration
                stop.stop()
                if (isCancelled()) throw IOException("Canceled")
            }
        }
        tus

        val outcome = uploader(limiter = BandwidthLimiter(KIB.toLong(), clock)).run(content(100 * KIB), stop = stop)

        assertEquals(UploadOutcome.Stopped, outcome)
        assertEquals(1, waits.size)
    }

    @Test
    fun `the limit is shared by all the uploads`() {
        val limiter = BandwidthLimiter(1000, harness.clock)

        try {
            limiter.acquire(1000) { false }
            limiter.acquire(500) { false }
            limiter.acquire(500) { false }
        } catch (e: Throwable) {
            throw AssertionError("The limiter failed: $e", e)
        }

        assertEquals(1.seconds, harness.clock.time)
    }

    @Test
    fun `the limit shortens the chunks down to 256 KiB and the server limit wins`() {
        val bytes = content(600 * KIB)
        tus

        uploader(limiter = BandwidthLimiter(1024, harness.clock)).run(bytes)
        assertEquals(listOf(256L * KIB, 256L * KIB, 88L * KIB), tus.patches.map { it.second })

        val before = tus.patches.size
        uploader().run(bytes, request = request(bytes, maxPatchBytes = 200L * KIB))
        assertEquals(listOf(200L * KIB, 200L * KIB, 200L * KIB), tus.patches.drop(before).map { it.second })
    }

    @Test
    fun `a token that expires again and again in a long upload is not a failure of the upload`() {
        val bytes = content(8 * 64 * KIB)
        var patches = 0
        tus.override = { if (it.method == "PATCH" && ++patches % 2 == 1) problem(401, "token_expired") else null }

        val outcome = uploader(chunk = 64L * KIB).run(bytes)

        assertEquals(UploadOutcome.Confirmed(UploadResult.CREATED), outcome)
        assertEquals(8, harness.session.refreshed.size)
        assertArrayEquals(bytes, tus.stored.toByteArray())
        assertTrue(harness.clock.sleeps.isEmpty())
    }

    @Test
    fun `a token that expires creating the resource is renewed`() {
        var posts = 0
        tus.override = { if (it.method == "POST" && ++posts == 1) problem(401, "token_expired") else null }

        assertEquals(UploadOutcome.Confirmed(UploadResult.CREATED), uploader().run(content(100)))
        assertEquals(1, harness.session.refreshed.size)
    }

    @Test
    fun `a server that rejects every token of a patch ends the upload`() {
        tus.override = { if (it.method == "PATCH") problem(401, "token_expired") else null }

        val failure = uploader().failureOf<ProtocolException>(content(100))

        assertEquals(401, failure.status)
        assertTrue(tus.patches.size in 2..5)
    }

    @Test
    fun `a session that cannot be renewed ends the upload at once`() {
        harness.session.renewable = false
        tus.override = { if (it.method == "PATCH" || it.method == "HEAD") problem(401, "token_expired") else null }

        val failure = uploader().failureOf<ProtocolException>(content(100))

        assertEquals(401, failure.status)
        assertEquals(1, tus.patches.size)
    }

    @Test
    fun `an upload already in progress is resumed where the server says`() {
        val bytes = content(600 * KIB)
        tus.create(bytes.size.toLong(), hashOf(bytes).toString())
        tus.append(bytes.copyOf(256 * KIB))
        tus.override = { if (it.method == "POST") problem(409, "upload_in_progress", "Location" to "/uploads/r1") else null }

        val outcome = uploader(chunk = 256L * KIB).run(bytes)

        assertEquals(UploadOutcome.Confirmed(UploadResult.CREATED), outcome)
        assertEquals(listOf("POST", "HEAD", "PATCH", "PATCH"), tus.methods)
        assertArrayEquals(bytes, tus.stored.toByteArray())
    }

    @Test
    fun `a resource is only followed on the server`() {
        for (location in listOf("http://elsewhere.invalid/uploads/x", "/uploads/a/b", "/files/x")) {
            tus.override = { if (it.method == "POST") answer(201, "", "Location" to location) else null }

            val failure = uploader().failureOf<ProtocolException>(content(100))

            assertEquals(location, ProtocolFailure.INVALID_ANSWER, failure.failure)
        }
        assertTrue(tus.patches.isEmpty())
    }

    @Test
    fun `a gone upload says how it ended`() {
        tus.override = {
            when {
                it.method == "PATCH" -> problem(410, "upload_gone")
                it.method == "GET" -> tus.status("cancelled")
                else -> null
            }
        }
        assertEquals(UploadOutcome.Gone, uploader().run(content(100)))

        tus.override = {
            when {
                it.method == "PATCH" -> problem(410, "upload_gone")
                it.method == "GET" -> tus.status("committed")
                else -> null
            }
        }
        assertEquals(UploadOutcome.Confirmed(UploadResult.CREATED, "v1"), uploader().run(content(100)))

        tus.override = {
            when {
                it.method == "PATCH" -> problem(410, "upload_gone")
                it.method == "GET" -> problem(404, "upload_not_found")
                else -> null
            }
        }
        assertEquals(UploadOutcome.Gone, uploader().run(content(100)))
    }

    @Test
    fun `a lost answer of the last patch is asked and nothing is sent again`() {
        val bytes = content(100)
        tus.override = { request ->
            if (request.method == "PATCH") {
                tus.handle(request)
                dropped()
            } else {
                null
            }
        }

        val outcome = uploader().run(bytes)

        assertEquals(UploadOutcome.Confirmed(UploadResult.CREATED, "v1"), outcome)
        assertEquals(listOf("POST", "PATCH", "GET"), tus.methods)
    }

    @Test
    fun `a busy storage is finalized after Retry-After`() {
        val bytes = content(100)
        tus.override = { request ->
            when {
                request.method == "PATCH" -> {
                    tus.append(bytes)
                    tus.state = "pending_retry"
                    problem(503, "blob_unavailable", "Retry-After" to "7")
                }
                request.path!!.endsWith("/finalize") -> {
                    tus.state = "committed"
                    answer(200, """{"result":"created","versionId":"v1"}""")
                }
                else -> null
            }
        }

        val outcome = uploader().run(bytes)

        assertEquals(UploadOutcome.Confirmed(UploadResult.CREATED, "v1"), outcome)
        assertEquals(listOf("POST", "PATCH", "GET", "POST", "GET"), tus.methods)
        assertEquals(listOf(7.seconds), harness.clock.sleeps)
    }

    @Test
    fun `an upload that is being finalized is waited for`() {
        var asked = 0
        tus.override = {
            when (it.method) {
                "PATCH" -> answer(202, """{"state":"finalizing"}""")
                "GET" -> tus.status(if (++asked < 3) "finalizing" else "committed")
                else -> null
            }
        }

        val outcome = uploader().run(content(100))

        assertEquals(UploadOutcome.Confirmed(UploadResult.CREATED, "v1"), outcome)
        assertEquals(listOf("POST", "PATCH", "GET", "GET", "GET"), tus.methods)
        assertEquals(2, harness.clock.sleeps.size)
    }

    @Test
    fun `an upload that is finalized for ever is given up`() {
        tus.override = {
            when (it.method) {
                "PATCH" -> answer(202, """{"state":"finalizing"}""")
                "GET" -> tus.status("finalizing")
                else -> null
            }
        }

        // The server answers: this is the file's trouble, not the network's.
        uploader().failureOf<RunStuck>(content(100))

        assertTrue(harness.clock.time.inWholeMinutes in 5..15)
    }

    @Test
    fun `an upload the server cannot finalize is not taken for a lost network`() {
        for (state in listOf("failed", "received", "pending_retry", "waiting", "receiving")) {
            tus.override = {
                when (it.method) {
                    "PATCH" -> answer(202, """{"state":"finalizing"}""")
                    "GET" -> tus.status(state)
                    else -> null
                }
            }

            uploader().failureOf<RunStuck>(content(100))
        }
    }

    @Test
    fun `a finalize without all the bytes resumes the upload`() {
        val bytes = content(100)
        var patches = 0
        tus.override = { request ->
            when {
                request.method == "PATCH" && ++patches == 1 -> problem(503, "storage_busy", "Retry-After" to "1")
                request.method == "GET" && patches == 1 -> tus.status("received")
                request.path!!.endsWith("/finalize") -> problem(409, "upload_not_received")
                else -> null
            }
        }

        val outcome = uploader().run(bytes)

        assertEquals(UploadOutcome.Confirmed(UploadResult.CREATED), outcome)
        assertEquals(listOf("POST", "PATCH", "GET", "POST", "HEAD", "PATCH"), tus.methods)
    }

    @Test
    fun `a wrong offset is corrected with HEAD`() {
        val bytes = content(600 * KIB)
        var patches = 0
        tus.override = { if (it.method == "PATCH" && ++patches == 2) answer(409) else null }

        val outcome = uploader(chunk = 256L * KIB).run(bytes)

        assertEquals(UploadOutcome.Confirmed(UploadResult.CREATED), outcome)
        assertEquals(listOf("POST", "PATCH", "PATCH", "HEAD", "PATCH", "PATCH"), tus.methods)
    }

    @Test
    fun `patches that never advance are given up`() {
        tus.override = { if (it.method == "PATCH") dropped() else null }

        uploader().failureOf<IOException>(content(600 * KIB), request = request(content(600 * KIB), maxPatchBytes = 256L * KIB))

        assertEquals(5, tus.patches.size)
        assertEquals(listOf(1.seconds, 2.seconds, 4.seconds, 8.seconds), harness.clock.sleeps)
    }

    @Test
    fun `too many uploads is waited for, but not for ever`() {
        var posts = 0
        tus.override = { if (it.method == "POST" && ++posts <= 3) problem(429, "too_many_uploads", "Retry-After" to "2") else null }

        assertEquals(UploadOutcome.Confirmed(UploadResult.CREATED), uploader().run(content(100)))
        assertEquals(listOf(2.seconds, 2.seconds, 2.seconds), harness.clock.sleeps)

        tus.override = { if (it.method == "POST") problem(429, "too_many_open_uploads") else null }

        val failure = uploader().failureOf<ProtocolException>(content(100))

        assertEquals(429, failure.status)
        assertEquals(11, tus.requests.count { it.method == "POST" } - 4)
    }

    @Test
    fun `a wait longer than five minutes is left to the caller`() {
        tus.override = { if (it.method == "POST") problem(503, "staging_full", "Retry-After" to "3600") else null }

        val failure = uploader().failureOf<ProtocolException>(content(100))

        assertEquals(3600.seconds, failure.retryAfter)
        assertTrue(harness.clock.sleeps.isEmpty())
    }

    @Test
    fun `an error of the plan is thrown to the caller`() {
        tus.override = { if (it.method == "POST") problem(409, "upload_not_ready") else null }

        val failure = uploader().failureOf<ProtocolException>(content(100))

        assertEquals("upload_not_ready", failure.code)
        assertEquals(listOf("POST"), tus.methods)
    }

    @Test
    fun `an empty file is confirmed without a patch`() {
        tus

        val outcome = uploader().run(ByteArray(0))

        assertEquals(UploadOutcome.Confirmed(UploadResult.CREATED, "v1"), outcome)
        assertEquals(listOf("POST", "GET"), tus.methods)
    }

    @Test
    fun `a file that cannot be opened creates no upload`() {
        val bytes = content(KIB)
        tus

        uploader().failureOf<UploadSourceException>(bytes, source = { throw FileNotFoundException("gone") })

        assertEquals(emptyList<String>(), tus.methods)
    }

    @Test
    fun `an abandoned upload is deleted at its resource`() {
        val bytes = content(KIB)
        tus.create(bytes.size.toLong(), hashOf(bytes).toString())

        uploader().abandon(request(bytes, "uploads/r1"), StopController())

        assertEquals(listOf("DELETE"), tus.methods)
        assertEquals("1.0.0", tus.requests.single().getHeader("Tus-Resumable"))
        assertNull(tus.resource)
    }

    @Test
    fun `an abandoned upload whose resource is not known is asked for and deleted`() {
        val bytes = content(KIB)
        tus.create(bytes.size.toLong(), hashOf(bytes).toString())
        tus.override = { if (it.method == "POST") problem(409, "upload_in_progress", "Location" to "/uploads/r1") else null }

        uploader().abandon(request(bytes), StopController())

        assertEquals(listOf("GET", "POST", "DELETE"), tus.methods)
        assertNull(tus.resource)
    }

    @Test
    fun `an abandoned upload that holds no resource only asks`() {
        tus.state = "ready"

        uploader().abandon(request(content(KIB)), StopController())

        assertEquals(listOf("GET"), tus.methods)
    }
}
