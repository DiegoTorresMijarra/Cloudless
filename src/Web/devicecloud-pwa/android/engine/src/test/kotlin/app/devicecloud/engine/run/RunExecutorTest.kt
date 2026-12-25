package app.devicecloud.engine.run

import app.devicecloud.engine.protocol.BackupProtocolClient
import app.devicecloud.engine.tus.UploadSourceException
import app.devicecloud.engine.platform.ConditionState
import app.devicecloud.engine.platform.IndexState
import app.devicecloud.engine.platform.LocalRunEntry
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.SourceProbe
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.SourceRef
import app.devicecloud.engine.platform.RootIdentity
import app.devicecloud.engine.platform.StopController
import app.devicecloud.engine.platform.fakes.FakeDeviceConditions
import app.devicecloud.engine.protocol.JobsResult
import app.devicecloud.engine.protocol.v1.RunTrigger
import app.devicecloud.engine.protocol.v1.AgentDeviceSettings
import app.devicecloud.engine.protocol.v1.ClientIssueCodes
import app.devicecloud.engine.protocol.v1.DeviceJobsResponse
import app.devicecloud.engine.protocol.v1.FileEntryResults
import app.devicecloud.engine.protocol.v1.IssueSeverity
import app.devicecloud.engine.protocol.v1.PendingUpload
import app.devicecloud.engine.protocol.v1.ContentHash
import app.devicecloud.engine.protocol.v1.ProtocolException
import app.devicecloud.engine.protocol.v1.ReplanResponse
import app.devicecloud.engine.protocol.v1.ReplanRequest
import app.devicecloud.engine.protocol.v1.RunDto
import app.devicecloud.engine.protocol.v1.RunIssue
import app.devicecloud.engine.protocol.v1.RunState
import app.devicecloud.engine.scan.sha
import app.devicecloud.engine.schedule.holdStoppedRuns
import app.devicecloud.engine.tus.BandwidthLimiter
import app.devicecloud.engine.tus.UploadOutcome
import app.devicecloud.engine.tus.UploadRequest
import app.devicecloud.engine.tus.UploadResult
import app.devicecloud.engine.tus.UploadSource
import java.io.IOException
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.CyclicBarrier
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import kotlin.time.Duration.Companion.minutes
import kotlin.time.Duration.Companion.seconds
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** A tus server as strict as the real one: it hashes what it receives and holds what it has committed. */
internal class UploadWorld {
    val world = PlanWorld()
    val server get() = world.server
    val scan get() = world.scan
    val conditions = FakeDeviceConditions()
    val limiter = BandwidthLimiter()
    val recheck = Channel<Unit>(Channel.UNLIMITED)
    val requests = CopyOnWriteArrayList<UploadRequest>()
    val contents = java.util.concurrent.ConcurrentHashMap<String, ByteArray>()
    private val running = AtomicInteger()
    val peak = AtomicInteger()

    /** Runs before the content is read; a non null answer is the answer of the upload. */
    var intercept: (UploadRequest, app.devicecloud.engine.platform.StopSignal) -> UploadOutcome? = { _, _ -> null }

    /** Runs once the upload has a resource. */
    var located: (UploadRequest) -> Unit = {}
    val abandoned = CopyOnWriteArrayList<UploadRequest>()
    var abandonError: IOException? = null

    private val files = object : FileUploader {
        override fun upload(
            request: UploadRequest,
            source: UploadSource,
            stop: app.devicecloud.engine.platform.StopSignal,
            onLocation: (String) -> Unit,
        ) = this@UploadWorld.upload(request, source, stop, onLocation)

        override fun abandon(request: UploadRequest, stop: app.devicecloud.engine.platform.StopSignal) {
            abandoned += request
            abandonError?.let { throw it }
        }
    }

    private fun upload(
        request: UploadRequest,
        source: UploadSource,
        stop: app.devicecloud.engine.platform.StopSignal,
        onLocation: (String) -> Unit,
    ): UploadOutcome {
        peak.accumulateAndGet(running.incrementAndGet(), ::maxOf)
        try {
            requests += request
            if (request.uploadId in server.committed) return UploadOutcome.Confirmed(UploadResult.CREATED)
            intercept(request, stop)?.let { return it }
            onLocation("/tus/${request.uploadId}")
            located(request)
            val bytes = source.open(0).use { it.readNBytes(request.size.toInt()) }
            if (ContentHash.PREFIX + sha(bytes) != request.sha256.toString()) {
                server.mismatched += "e-" + request.nodePath.removePrefix("docs/")
                return UploadOutcome.HashMismatch
            }
            contents[request.nodePath] = bytes
            server.committed += request.uploadId
            return UploadOutcome.Confirmed(UploadResult.CREATED)
        } finally {
            running.decrementAndGet()
        }
    }

    var protocol: app.devicecloud.engine.protocol.BackupProtocolClient = server.client
    var pause: suspend (kotlin.time.Duration) -> Unit = { world.pauses += it }

    fun executor() = RunExecutor(
        protocol,
        scan.gate,
        app.devicecloud.engine.scan.SourceScanner(scan.gate, scan.clock, scan.engine(), scan.settings),
        app.devicecloud.engine.scan.DeletionDetector(scan.gate, scan.settings),
        world.scheduler,
        scan.clock,
        scan.stop,
        { world.reader },
        conditions,
        files,
        limiter,
        scan.settings,
        { "id-${ids.incrementAndGet()}" },
        { pause(it) },
        { recheck.receive() },
    )

    private val ids = AtomicInteger()

    fun run(trigger: RunTrigger = RunTrigger.SCHEDULED, maxConcurrent: Int = 1): RunOutcome = runBlocking {
        withTimeout(20.seconds) {
            scan.withPermit { executor().run(world.job, trigger, scan.limits.copy(maxConcurrentUploads = maxConcurrent), it) }
        }
    }

    fun entries(): List<LocalRunEntry> {
        val first = world.runs().last().id
        return world.read { runEntries(first, -1, 10_000) }
    }
    fun entry(path: String) = entries().first { it.relativePath == path }
    fun state(path: String) = scan.entry(path)?.state
    fun issues(): List<app.devicecloud.engine.platform.LocalRunIssue> {
        val last = world.lastRun().id
        return world.read { runIssues(last) }
    }
    fun uploaded() = requests.map { it.nodePath.removePrefix("docs/") }.sorted()
}

class RunExecutorTest {
    private val u = UploadWorld()

    private fun completed(outcome: RunOutcome) = assertTrue("expected Completed, was $outcome", outcome is RunOutcome.Completed)

    @Test
    fun `at most two files are uploaded at once and all are confirmed`() {
        val paths = (0 until 10).map { "f$it" }.toTypedArray()
        u.world.write(*paths)
        val together = CyclicBarrier(2)
        u.intercept = { _, _ -> together.await(5, TimeUnit.SECONDS); null }

        completed(u.run(maxConcurrent = 4))

        assertEquals(2, u.peak.get())
        assertEquals(10, u.contents.size)
        paths.forEach { assertEquals(it, IndexState.Confirmed, u.state(it)) }
        assertEquals(1, u.server.completes.size)
        assertEquals(RunPhase.Done, u.world.lastRun().phase)
    }

    @Test
    fun `a stop does not outlive the run it stopped`() {
        u.world.write("photo")
        u.intercept = { _, _ -> runBlocking { u.scan.store.holdStoppedRuns(u.scan.clock) }; null }

        completed(u.run())

        assertNull(u.world.read { config("scheduler.stoppedAt:" + u.world.job.id) })
    }

    @Test
    fun `a content that changed after the hash is hashed again, replanned and uploaded`() {
        u.world.write("photo")
        var edited = false
        u.intercept = { _, _ ->
            if (!edited) {
                edited = true
                u.scan.write("photo", "edited!")
            }
            null
        }

        completed(u.run())

        val replan = u.server.replans.single()
        assertEquals("sha256:" + sha("edited!".toByteArray()), replan.sha256.toString())
        assertEquals("again-e-photo", u.requests.last().uploadId)
        assertArrayEquals("edited!".toByteArray(), u.contents.getValue("docs/photo"))
        assertEquals(sha("edited!".toByteArray()), u.scan.entry("photo")!!.sha256)
        assertEquals(IndexState.Confirmed, u.state("photo"))
    }

    @Test
    fun `a file that never stops changing is left as skipped after five replans`() {
        u.world.write("log")
        var version = 0
        u.intercept = { _, _ -> u.scan.write("log", "version ${++version}"); null }

        completed(u.run())

        assertEquals(5, u.server.replans.size)
        assertEquals("skipped", u.entry("log").result)
        assertNotEquals(IndexState.Confirmed, u.state("log"))
    }

    @Test
    fun `a source that goes away in the middle of the uploads keeps its files pending`() {
        u.world.write("a", "b", "c")
        u.intercept = { _, _ ->
            u.scan.files.unmount("primary")
            throw UploadSourceException("The file cannot be read.")
        }

        completed(u.run())

        assertEquals(1, u.requests.size)
        assertEquals(listOf("upload", "upload", "upload"), u.entries().map { it.result })
        assertEquals(listOf(null), u.issues().map { it.relativePath })
        assertTrue(u.abandoned.isEmpty())
    }

    @Test
    fun `the issues of a run are not read again for every file that cannot be uploaded`() {
        val paths = (0 until 40).map { "f$it" }.toTypedArray()
        u.world.write(*paths)
        var before: Int? = null
        u.intercept = { _, _ ->
            if (before == null) before = u.scan.store.issueReads
            throw UploadSourceException("The file cannot be read.")
        }

        completed(u.run())

        assertEquals(40, u.issues().count { it.code == ClientIssueCodes.UNREADABLE })
        // Once to know what is there and once to complete (the assertion above reads them too).
        val reads = u.scan.store.issueReads - before!! - 1
        assertTrue("the issues were read $reads times", reads <= 3)
    }

    @Test
    fun `leaving the unmetered network pauses at a safe point and keeps the Run open`() {
        u.world.job = u.world.job.copy(schedule = u.world.job.schedule.copy(wifiOnly = true))
        u.world.write("a", "b")
        u.intercept = { _, stop ->
            u.conditions.network = ConditionState.NotMet
            u.recheck.trySend(Unit)
            runBlocking { withTimeout(5.seconds) { stop.requested().first { it != null } } }
            UploadOutcome.Stopped
        }

        val outcome = u.run()

        assertEquals(RunOutcome.Paused, outcome)
        assertEquals(1, u.requests.size)
        assertTrue(u.server.cancels.isEmpty())
        assertTrue(u.server.completes.isEmpty())
        assertEquals(RunPhase.Uploading, u.world.lastRun().phase)
        assertNotEquals(IndexState.Confirmed, u.state("a"))

        u.conditions.network = ConditionState.Met
        u.intercept = { _, _ -> null }
        completed(u.run())
        assertEquals(IndexState.Confirmed, u.state("a"))
    }

    @Test
    fun `a scheduled Run does not start to upload without its condition, a manual one does`() {
        u.world.job = u.world.job.copy(schedule = u.world.job.schedule.copy(chargingOnly = true))
        u.conditions.power = ConditionState.NotMet
        u.world.write("a")

        assertEquals(RunOutcome.Paused, u.run())
        assertTrue(u.requests.isEmpty())

        completed(u.run(RunTrigger.MANUAL))
        assertEquals(IndexState.Confirmed, u.state("a"))
    }

    @Test
    fun `a full staging area is waited for and nothing confirmed is lost`() {
        u.world.write("a", "b")
        var full = true
        u.intercept = { request, _ ->
            if (request.nodePath == "docs/b" && full) {
                full = false
                throw ProtocolException(503, "staging_full", retryable = true, retryAfter = 60.seconds)
            }
            null
        }

        val first = u.run()

        assertTrue("$first", first is RunOutcome.Deferred && first.retryAfter == 60.seconds)
        assertTrue("${u.world.pauses}", u.world.pauses.any { it >= 60.seconds })
        assertEquals(IndexState.Confirmed, u.state("a"))
        assertEquals(RunPhase.Uploading, u.world.lastRun().phase)
        assertTrue(u.server.completes.isEmpty())

        completed(u.run())
        assertEquals(listOf("a", "b", "b"), u.uploaded())
        assertEquals(IndexState.Confirmed, u.state("b"))
    }

    @Test
    fun `three retryable rejections in a row stop new uploads and an entry fails for good after three attempts`() {
        u.world.write("a", "b", "c", "d", "e")
        u.intercept = { _, _ -> throw ProtocolException(500, "internal_error", retryable = true) }

        val first = u.run()

        assertTrue("$first", first is RunOutcome.Interrupted)
        assertEquals(3, u.requests.size)

        u.run()
        u.run()
        u.run()
        u.run()

        assertEquals(List(5) { "upload_failed" }, u.entries().map { it.result })
        assertEquals(15, u.requests.size)
        assertEquals(1, u.server.completes.size)
    }

    @Test
    fun `a write refused by the server leaves the index unconfirmed and the entry denied`() {
        u.scan.index("a", "old", state = IndexState.Confirmed)
        u.world.write("a", "b")
        u.intercept = { request, _ ->
            if (request.nodePath != "docs/a") {
                null
            } else {
                u.server.refused += request.uploadId
                UploadOutcome.Denied(ProtocolException(403, "node_action_denied"))
            }
        }

        completed(u.run())

        assertEquals("denied", u.entry("a").result)
        assertEquals(IndexState.Pending, u.state("a"))
        assertEquals(IndexState.Confirmed, u.state("b"))
    }

    @Test
    fun `a quota refusal of a Run that the server has ended stops the other uploads`() {
        u.world.write("a", "b", "c")
        u.intercept = { _, _ ->
            u.server.getRunAnswer = { u.server.run!!.copy(state = RunState.FAILED, endReason = "quota_exceeded") }
            UploadOutcome.Denied(ProtocolException(403, "quota_exceeded"))
        }

        val outcome = u.run()

        assertTrue("$outcome", outcome is RunOutcome.Ended)
        assertEquals(1, u.requests.size)
        assertEquals(RunPhase.Failed, u.world.lastRun().phase)
        assertTrue(u.world.note("quota_exceeded:job-1") != null)
        listOf("a", "b", "c").forEach { assertNotEquals(IndexState.Confirmed, u.state(it)) }
    }

    @Test
    fun `a quota refusal of one upload leaves the Run alive and the others go on`() {
        u.world.write("a", "b", "c")
        u.intercept = { request, _ ->
            if (request.nodePath == "docs/a") UploadOutcome.Denied(ProtocolException(507, "quota_exceeded")) else null
        }

        val outcome = u.run()

        assertTrue("$outcome", outcome is RunOutcome.Completed)
        assertEquals(listOf("a", "b", "c"), u.requests.map { it.nodePath.substringAfter("/") }.sorted())
        assertNotEquals(IndexState.Confirmed, u.state("a"))
        listOf("b", "c").forEach { assertEquals(it, IndexState.Confirmed, u.state(it)) }
    }

    @Test
    fun `a completed Run whose report has a quota refusal keeps the note of the quota`() {
        u.world.write("a", "b")
        u.intercept = { request, _ ->
            if (request.nodePath == "docs/a") UploadOutcome.Denied(ProtocolException(507, "quota_exceeded")) else null
        }
        u.server.report = { id -> aReport(id, issues = listOf(RunIssue("docs/a", "quota_exceeded", IssueSeverity.ERROR))) }

        completed(u.run())

        assertTrue(u.world.note("quota_exceeded:job-1") != null)
    }

    /** Counts the listings and may lose a replan, with or without the server having applied it. */
    private class Flaky(private val real: BackupProtocolClient) : BackupProtocolClient by real {
        var listings = 0
        var loseReplan = false
        var replanArrives = true
        var cutListingAfter: Int? = null
        var unlisted: String? = null

        override fun listPendingUploads(runId: String): Sequence<PendingUpload> {
            listings++
            val cut = cutListingAfter.also { cutListingAfter = null }
            val listed = real.listPendingUploads(runId).filter { it.entryId != unlisted }
            return if (cut == null) listed else sequence {
                yieldAll(listed.take(cut))
                throw IOException("the listing is cut")
            }
        }

        override fun replan(runId: String, request: ReplanRequest): ReplanResponse {
            if (!loseReplan) return real.replan(runId, request)
            loseReplan = false
            if (replanArrives) real.replan(runId, request)
            throw IOException("the answer of the replan is lost")
        }
    }

    private fun flaky() = Flaky(u.server.client).also { u.protocol = it }

    @Test
    fun `the slices of a run that the device planned do not list the pending uploads again`() {
        val protocol = flaky()
        u.world.write("a", "b")
        var cut = true
        u.intercept = { _, _ -> if (cut) throw IOException("no network").also { cut = false } else null }

        val first = u.run()
        assertTrue("$first", first is RunOutcome.Interrupted)
        completed(u.run())

        assertEquals("listings of pending uploads", 0, protocol.listings)
    }

    @Test
    fun `an adoption cut in the middle is done again in the next slice`() {
        val protocol = flaky()
        u.world.write("x", "y")
        runOpenInTheServer()
        u.server.pendingUploads += adoptable("x")
        u.server.pendingUploads += adoptable("y")
        protocol.cutListingAfter = 1

        val first = u.run()
        assertTrue("$first", first is RunOutcome.Interrupted)
        completed(u.run())

        assertEquals(IndexState.Confirmed, u.state("x"))
        assertEquals(IndexState.Confirmed, u.state("y"))
        assertEquals(2, protocol.listings)
    }

    @Test
    fun `a replan whose answer was lost is recovered from the pending uploads`() = lostReplan(arrives = true)

    @Test
    fun `a replan that never arrived is asked again`() = lostReplan(arrives = false)

    @Test
    fun `a replan that never arrived is asked again when the server does not list the entry`() =
        lostReplan(arrives = false, unlisted = true)

    private fun lostReplan(arrives: Boolean, unlisted: Boolean = false) {
        val protocol = flaky()
        protocol.loseReplan = true
        protocol.replanArrives = arrives
        if (unlisted) protocol.unlisted = "e-photo"
        u.world.write("photo")
        var edit = true
        u.intercept = { _, _ -> if (edit) u.scan.write("photo", "edited!").also { edit = false }; null }

        val first = u.run()
        assertTrue("$first", first is RunOutcome.Interrupted)
        completed(u.run())

        assertEquals("edited!", u.contents.getValue("docs/photo").toString(Charsets.UTF_8))
        assertEquals(IndexState.Confirmed, u.state("photo"))
    }

    @Test
    fun `a file that shrank while it was sent is changing, not unreadable`() {
        u.world.write("a", "b")
        u.intercept = { request, _ ->
            if (request.nodePath == "docs/a") {
                u.located(request)
                throw UploadSourceException("The file is shorter than its size in the plan.", shrunk = true)
            }
            null
        }

        completed(u.run())

        assertEquals(listOf(ClientIssueCodes.FILE_CHANGING), u.issues().map { it.code })
        assertNotEquals(IndexState.Confirmed, u.state("a"))
        assertEquals(IndexState.Confirmed, u.state("b"))
    }

    @Test
    fun `no link is confirmed from a report that may have left issues out`() {
        u.world.write("a")
        u.server.result = { FileEntryResults.LINK }
        u.server.report = { id -> aReport(id, issues = List(1000) { RunIssue("docs/other$it", "not_uploaded", IssueSeverity.ERROR) }) }

        completed(u.run())

        assertEquals(IndexState.Pending, u.state("a"))
    }

    @Test
    fun `the index keeps the date of the scan and not the one that travelled`() {
        u.world.write("photo")
        var edit = true
        u.intercept = { _, _ -> if (edit) u.scan.write("photo", "edited!").also { edit = false }; null }

        completed(u.run())

        assertNotEquals("the content changed under the same date", u.scan.t0, u.requests.last().mtime)
        assertEquals(u.scan.t0, u.scan.entry("photo")!!.mtimeUtc)
    }

    @Test
    fun `completing a run sends at most a thousand client issues`() {
        u.world.write(*Array(1001) { "f$it" })
        u.intercept = { _, _ -> throw UploadSourceException("The file cannot be read.") }

        completed(u.run())

        assertEquals(1000, u.server.completes.single().clientIssues.size)
    }

    private fun adoptable(path: String) = PendingUpload(
        "e-$path", "docs", path, 1, ContentHash.parse(ContentHash.PREFIX + sha(path.toByteArray())), "u-$path",
    )

    private fun runOpenInTheServer() {
        u.server.run = RunDto("run-9", "job-1", RunState.UPLOADING, null, 1, u.scan.clock.wallNow(), 0, 0)
    }

    @Test
    fun `pending uploads that only the server knows do not start without the conditions`() {
        u.world.job = u.world.job.copy(schedule = u.world.job.schedule.copy(wifiOnly = true))
        u.conditions.network = ConditionState.NotMet
        u.world.write("x")
        runOpenInTheServer()
        u.server.pendingUploads += adoptable("x")

        assertEquals(RunOutcome.Paused, u.run())

        assertTrue("uploaded over a metered network: ${u.requests}", u.requests.isEmpty())
    }

    @Test
    fun `the adopted upload of a file that is gone is abandoned, and a failure to do so changes nothing else`() {
        u.world.write("x")
        runOpenInTheServer()
        u.server.pendingUploads += adoptable("gone")
        u.server.pendingUploads += adoptable("x")
        u.abandonError = IOException("no answer")

        completed(u.run())

        assertEquals(listOf("u-gone"), u.abandoned.map { it.uploadId })
        assertEquals("client_error", u.entry("gone").result)
        assertEquals(IndexState.Confirmed, u.state("x"))
    }

    @Test
    fun `an adopted upload that was committed does not confirm a file that has another content now`() {
        u.world.write("x")
        u.scan.write("x", "other", u.scan.t0.plusSeconds(60))
        runOpenInTheServer()
        u.server.pendingUploads += adoptable("x")
        // Committed between the list of pending uploads and this one.
        u.intercept = { request, _ ->
            u.server.committed += request.uploadId
            UploadOutcome.Confirmed(UploadResult.CREATED)
        }

        completed(u.run())

        assertEquals(IndexState.Pending, u.state("x"))
        assertNull(u.scan.entry("x")!!.confirmedAt)
    }

    @Test
    fun `an adopted upload of a content changed under the same date is planned again with the moment it was seen`() {
        u.scan.write("x", "y")
        runOpenInTheServer()
        u.server.pendingUploads += adoptable("x")

        completed(u.run())

        assertEquals(u.scan.clock.wallNow(), u.server.replans.single().mtime)
        assertEquals(IndexState.Confirmed, u.state("x"))
        assertEquals(sha("y".toByteArray()), u.scan.entry("x")!!.sha256)
    }

    @Test
    fun `an adopted upload of a file that does not stop changing is skipped and abandoned`() {
        u.world.write("x")
        runOpenInTheServer()
        u.server.pendingUploads += adoptable("x")
        val real = u.world.reader
        var reads = 0L
        u.world.reader = object : SourceReader by real {
            override suspend fun openRead(source: SourceRef, path: String) =
                u.scan.write(path, path, u.scan.t0.plusSeconds(++reads)).let { real.openRead(source, path) }
        }

        completed(u.run())

        assertTrue(u.requests.isEmpty())
        assertEquals("skipped", u.entry("x").result)
        assertTrue(u.issues().any { it.code == ClientIssueCodes.FILE_CHANGING })
        assertEquals(listOf("u-x"), u.abandoned.map { it.uploadId })
    }

    @Test
    fun `an upload refused for good is abandoned at its resource`() {
        u.world.write("a", "b")
        u.located = { if (it.nodePath == "docs/a") throw ProtocolException(400, "upload_metadata_mismatch") }

        completed(u.run())

        assertEquals("upload_failed", u.entry("a").result)
        assertEquals(listOf("/tus/${u.entry("a").uploadId}"), u.abandoned.map { it.location })
    }

    @Test
    fun `complete carries the client issues and the report is stored`() {
        u.world.write("a", "b", "c", "d")
        u.intercept = { request, _ ->
            if (request.nodePath != "docs/d") throw app.devicecloud.engine.tus.UploadSourceException("unreadable")
            null
        }
        u.server.report = { id ->
            aReport(id, RunState.COMPLETED_WITH_ERRORS, listOf(RunIssue("docs/a", ClientIssueCodes.UNREADABLE, IssueSeverity.ERROR)))
        }

        val outcome = u.run()

        completed(outcome)
        val sent = u.server.completes.single().clientIssues!!
        assertEquals(listOf("a", "b", "c"), sent.map { it.path }.sorted())
        assertEquals(setOf(ClientIssueCodes.UNREADABLE), sent.map { it.code }.toSet())
        assertEquals(RunState.COMPLETED_WITH_ERRORS, (outcome as RunOutcome.Completed).report.state)
        assertTrue(u.world.lastRun().statsJson!!, u.world.lastRun().statsJson!!.contains("completed_with_errors"))
        assertEquals(IndexState.Confirmed, u.state("d"))
    }

    @Test
    fun `a stop between chunks leaves the Run open and the next call goes on`() {
        u.world.write("a", "b", "c")
        u.intercept = { request, _ ->
            if (request.nodePath != "docs/b") {
                null
            } else {
                u.scan.stop.stop()
                UploadOutcome.Stopped
            }
        }

        assertEquals(RunOutcome.Stopped, u.run())
        assertEquals(listOf("a", "b"), u.uploaded())
        assertEquals(IndexState.Confirmed, u.state("a"))
        assertNotEquals(IndexState.Confirmed, u.state("b"))
        assertTrue(u.server.completes.isEmpty() && u.server.cancels.isEmpty())

        u.scan.stop = StopController()
        u.intercept = { _, _ -> null }
        completed(u.run())
        assertEquals(listOf("a", "b", "b", "c"), u.uploaded())
        assertEquals(1, u.server.opened)
    }

    @Test
    fun `an open manual Run is still manual for the scheduler`() {
        u.world.write("a")
        u.server.completeError = { IOException("cut") }

        assertTrue(u.run(RunTrigger.MANUAL) is RunOutcome.Interrupted)

        assertEquals(RunTrigger.MANUAL.wire, u.world.lastRun().trigger)
    }

    @Test
    fun `a lost answer of complete repeats it without opening another Run`() {
        u.world.write("a")
        u.server.completeError = { if (it == 1) IOException("cut") else null }

        assertTrue(u.run() is RunOutcome.Interrupted)
        assertEquals(RunPhase.Completing, u.world.lastRun().phase)

        completed(u.run())
        assertEquals(2, u.server.completes.size)
        assertEquals(1, u.server.opened)
        assertEquals(1, u.requests.size)
        assertEquals(RunPhase.Done, u.world.lastRun().phase)
    }

    @Test
    fun `a content committed whose answer was lost is confirmed without being read again`() {
        u.world.write("a", "b")
        var cut = true
        u.intercept = { request, _ ->
            if (request.nodePath == "docs/a" && cut) {
                cut = false
                u.server.committed += request.uploadId
                throw IOException("the answer is lost")
            }
            null
        }

        val first = u.run()
        assertTrue("$first", first is RunOutcome.Interrupted)
        assertNotEquals(IndexState.Confirmed, u.state("a"))
        u.scan.write("a", "changed afterwards")

        completed(u.run())

        assertEquals(IndexState.Confirmed, u.state("a"))
        // What is confirmed is what the server holds, not what the file says now.
        assertEquals(sha("a".toByteArray()), u.scan.entry("a")!!.sha256)
        assertNull(u.contents["docs/a"])
        assertTrue(u.server.replans.isEmpty())
    }

    @Test
    fun `the pending uploads of the server are adopted when there is no local Run`() {
        u.world.write("x")
        u.server.run = RunDto("run-9", "job-1", RunState.UPLOADING, null, 1, u.scan.clock.wallNow(), 0, 0)
        u.server.pendingUploads += PendingUpload("e-x", "docs", "x", 1, ContentHash.parse(ContentHash.PREFIX + sha("x".toByteArray())), "u-x")

        completed(u.run())

        assertEquals("run-9", u.requests.single().runId)
        assertEquals(u.scan.t0, u.requests.single().mtime)
        assertEquals(IndexState.Confirmed, u.state("x"))
    }

    @Test
    fun `a link is confirmed only when the report has no issue for its path`() {
        u.world.write("a", "b")
        u.server.result = { FileEntryResults.LINK }
        u.server.report = { id -> aReport(id, issues = listOf(RunIssue("docs/b", "not_uploaded", IssueSeverity.ERROR))) }

        completed(u.run())

        assertEquals(IndexState.Confirmed, u.state("a"))
        assertEquals(IndexState.Pending, u.state("b"))
    }

    @Test
    fun `a source whose access is lost does not upload what is pending`() {
        u.world.write("a")
        // Planned with access, uploaded without it.
        u.world.plan()
        val real = u.world.reader
        u.world.reader = object : SourceReader by real {
            override suspend fun probe(source: SourceRef, baseline: RootIdentity?) = SourceProbe.AccessLost
        }

        completed(u.run())

        assertTrue(u.requests.isEmpty())
        assertNotEquals(IndexState.Confirmed, u.state("a"))
        assertTrue(u.issues().any { it.code == ClientIssueCodes.CLIENT_SOURCE_ACCESS_LOST })
    }

    @Test
    fun `a Run abandoned by its maximum duration goes on in a new one, once`() {
        u.world.write("a")
        u.server.completeError = { ProtocolException(409, "run_not_active") }
        u.server.getRunAnswer = { id ->
            RunDto(id, "job-1", RunState.ABANDONED, null, 1, u.scan.clock.wallNow(), 0, 0, endReason = "max_duration")
        }

        val outcome = u.run()

        assertEquals(2, u.server.opened)
        assertTrue("$outcome", outcome is RunOutcome.Ended)
    }

    @Test
    fun `an unexpected failure cancels the Run as failed`() {
        u.world.write("a")
        u.intercept = { _, _ -> throw IllegalStateException("broken") }

        val outcome = u.run()

        assertTrue("$outcome", outcome is RunOutcome.Failed)
        assertTrue(u.server.cancels.single().failed)
        assertEquals(RunPhase.Failed, u.world.lastRun().phase)
    }

    @Test
    fun `the upload limit of the Device reaches the limiter`() {
        u.world.jobsAnswer = {
            JobsResult.Modified(
                DeviceJobsResponse("device-1", u.scan.clock.wallNow(), listOf(u.world.job), AgentDeviceSettings(1_000_000L)),
                "etag",
            )
        }
        runBlocking { u.world.scheduler.refresh() }
        u.world.write("a")

        completed(u.run())

        assertEquals(1_000_000L, runBlocking { u.world.scheduler.uploadBandwidthLimit() })
        assertEquals(1_000_000L, u.limiter.bytesPerSecond)
    }
}
