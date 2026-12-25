package app.devicecloud.engine.scan

import app.devicecloud.engine.platform.AccessState
import app.devicecloud.engine.platform.BaselineState
import app.devicecloud.engine.platform.IndexState
import app.devicecloud.engine.platform.LastProbe
import app.devicecloud.engine.platform.MissingCheck
import app.devicecloud.engine.platform.ProbeCache
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.SourceRef
import app.devicecloud.engine.platform.SourceStateKind
import app.devicecloud.engine.platform.fakes.InMemoryMediaStoreReader
import app.devicecloud.engine.platform.fakes.InMemorySourceReader
import app.devicecloud.engine.protocol.v1.AgentFilters
import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.AgentJobSource
import app.devicecloud.engine.protocol.v1.ClientIssueCodes
import app.devicecloud.engine.protocol.v1.DeleteMode
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

private const val SD = "1a2b-3c4d"
private const val PRIMARY = InMemoryMediaStoreReader.PRIMARY_VOLUME

/** A phone running one source Run after another, as the engine would. */
private class PhoneWorld(mediaStore: Boolean = false) {
    val scan = ScanWorld()
    val files = scan.files
    val media = if (mediaStore) InMemoryMediaStoreReader(files) else null
    val reader: SourceReader = media ?: scan.memory
    var deleteMode = DeleteMode.PROPAGATE
    var deviceRoot = "node-1"
    var source = AgentJobSource(
        "docs",
        if (mediaStore) InMemoryMediaStoreReader.CLIENT_PATH else InMemorySourceReader.folder("primary", "Docs").clientPath,
        null,
    )
    private var runs = 0

    init {
        if (mediaStore) {
            files.unmount("primary")
            files.mount(PRIMARY)
            files.mount(SD)
        }
    }

    private fun job(): AgentJob =
        aJob(source, scan.filters).copy(deleteMode = deleteMode, deviceRootNodeId = deviceRoot)

    class Run(val outcome: SourceScanOutcome, val sink: RecordingSink, val scanId: String) {
        val codes get() = sink.issues.map { it.code }
    }

    fun run(): Run = runBlocking {
        val sink = RecordingSink()
        val scanId = "run-${++runs}"
        val request = ScanRequest(job(), source, reader, scanId, scan.limits)
        val outcome = scan.withPermit {
            SourceScanner(scan.gate, scan.clock, scan.engine(), scan.settings).scan(request, it, sink)
        }
        Run(outcome, sink, scanId)
    }

    /** A Run whose candidates the server accepted, so that they are in the index. */
    fun backUp(): Run = run().also { run ->
        run.sink.candidates.forEach {
            scan.put(
                app.devicecloud.engine.platform.IndexEntry(
                    "job-1", "docs", it.relativePath, it.size, it.sourceMtimeUtc ?: it.mtimeUtc, it.sha256,
                    IndexState.Confirmed, null, run.scanId, scan.clock.wallNow(), it.changeSeenAtUtc,
                ),
            )
        }
    }

    fun batches(run: Run): List<List<String>> = runBlocking {
        val scope = run.outcome.deletions ?: return@runBlocking emptyList()
        val detector = DeletionDetector(scan.gate, scan.settings)
        val batches = mutableListOf<List<String>>()
        var after: String? = null
        do {
            val batch = scan.withPermit { detector.nextBatch(scope, it, after) }
            batches.add(batch.paths)
            after = batch.next
        } while (after != null)
        batches
    }

    fun deletions(run: Run): List<String> = batches(run).flatten()

    fun state() = runBlocking { scan.store.transaction { sourceStates("job-1").firstOrNull { it.sourceName == "docs" } } }

    fun entry(path: String) = scan.entry(path)

    fun notes() = runBlocking { scan.store.transaction { statusNotes() } }

    fun write(path: String, text: String = path) = scan.write(path, text)

    fun delete(path: String) = files.delete("primary", "Docs/$path")

    fun photo(volume: String, path: String) = files.write(volume, path, "$volume/$path".toByteArray(), scan.t0)
}

class SourceScannerTest {
    private fun phone(vararg names: String) = PhoneWorld().apply { names.forEach { write(it) } }

    private fun gallery(primary: Int = 3, card: Int = 3) = PhoneWorld(mediaStore = true).apply {
        repeat(primary) { photo(PRIMARY, "DCIM/p$it.jpg") }
        repeat(card) { photo(SD, "DCIM/s$it.jpg") }
    }

    // Safeguards of a folder (§4.3, §4.5, agente-pc §4.7).

    @Test
    fun theFirstCompleteScanSetsTheBaselineAndDeletesNothing() {
        val world = phone("a", "b")
        // Left by a Run that did not finish the scan: there was no baseline then.
        world.scan.index("gone")

        val run = world.run()

        assertEquals(BaselineState.Established, world.state()?.baseline)
        assertEquals(SourceStateKind.SafTree, world.state()?.kind)
        assertEquals(LastProbe.Ok, world.state()?.lastProbe)
        assertNotNull(world.state()?.rootIdentity)
        assertNull(world.entry("gone"))
        assertEquals(emptyList<String>(), world.deletions(run))
    }

    @Test
    fun aDeletedFileIsTheOnlyDeletion() {
        val world = phone(*Array(10) { "f$it" }).apply { backUp() }
        world.delete("f3")

        val run = world.run()

        assertEquals(listOf("f3"), world.deletions(run))
        assertEquals(IndexState.Confirmed, world.entry("f3")?.state)
    }

    @Test
    fun anUnsentDeletionIsFoundAgainByTheNextRun() {
        val world = phone("a", "b").apply { backUp() }
        world.delete("a")
        world.run()

        assertEquals(listOf("a"), world.deletions(world.run()))
    }

    @Test
    fun anIncompleteScanNeitherSetsTheBaselineNorDeletes() {
        val first = phone("sub/a", "b")
        first.files.failListing("primary", "Docs/sub")
        first.run()
        assertEquals(BaselineState.None, first.state()?.baseline)

        val world = phone("sub/a", "b", "c").apply { backUp() }
        world.delete("c")
        world.files.failListing("primary", "Docs/sub")

        val run = world.run()

        assertNull(run.outcome.deletions)
        assertEquals(false, run.outcome.voided)
        assertEquals(BaselineState.Established, world.state()?.baseline)
    }

    @Test
    fun aRevokedPermissionDeletesNothingAndKeepsTheBaseline() {
        val world = phone(*Array(400) { "f$it" }).apply { backUp() }
        val identity = world.state()?.rootIdentity
        world.scan.memory.accessGranted = false

        val run = world.run()

        assertEquals(listOf(ClientIssueCodes.CLIENT_SOURCE_ACCESS_LOST), run.codes)
        assertNull(run.outcome.deletions)
        assertEquals(AccessState.Lost, world.state()?.accessState)
        assertEquals(BaselineState.Established, world.state()?.baseline)
        assertEquals(identity, world.state()?.rootIdentity)
        assertEquals(IndexState.Confirmed, world.entry("f0")?.state)
    }

    @Test
    fun aMissingRootAnUnsupportedPathAndAFailedProbeAreReportedWithoutScanning() {
        val world = phone("a").apply { backUp() }

        world.files.unmount("primary")
        val missing = world.run()
        assertEquals(listOf(ClientIssueCodes.SOURCE_NOT_FOUND), missing.codes)
        assertEquals(LastProbe.NotFound, world.state()?.lastProbe)
        assertEquals(false, world.state()?.lastScanComplete)

        world.files.mount("primary")
        world.scan.memory.failProbe = true
        assertEquals(listOf(ClientIssueCodes.UNREADABLE), world.run().codes)
        assertEquals(LastProbe.Error, world.state()?.lastProbe)

        world.scan.memory.failProbe = false
        world.source = world.source.copy(clientPath = "D:\\Docs")
        assertEquals(listOf(ClientIssueCodes.SOURCE_UNSUPPORTED), world.run().codes)
        assertEquals(LastProbe.Unsupported, world.state()?.lastProbe)
    }

    @Test
    fun anotherRootAtTheSamePathDeletesNothingAndRebuildsTheBaseline() {
        val world = phone("a", "b").apply { backUp() }
        val identity = world.state()?.rootIdentity
        world.files.delete("primary", "Docs")
        world.write("b")

        val run = world.run()

        assertEquals(listOf(ClientIssueCodes.SOURCE_CHANGED), run.codes)
        assertEquals(emptyList<String>(), world.deletions(run))
        assertEquals(BaselineState.Established, world.state()?.baseline)
        assertTrue(world.state()?.rootIdentity != identity)
        assertNull(world.entry("a"))
        assertEquals(emptyList<String>(), world.deletions(world.run()))
    }

    @Test
    fun aChangedRootLeavesNoBaselineEvenIfItsScanDoesNotFinish() {
        val world = phone("a").apply { backUp() }
        world.files.delete("primary", "Docs")
        world.write("sub/x")
        world.files.failListing("primary", "Docs/sub")

        world.run()

        assertEquals(BaselineState.None, world.state()?.baseline)
        assertNull(world.state()?.rootIdentity)
    }

    @Test
    fun anEmptiedFolderWithABaselineIsSuspicious() {
        val world = phone("a", "b").apply { backUp() }
        val identity = world.state()?.rootIdentity
        world.delete("a")
        world.delete("b")

        val run = world.run()

        assertEquals(listOf(ClientIssueCodes.SOURCE_SUSPICIOUS_EMPTY), run.codes)
        assertNull(run.outcome.deletions)
        assertEquals(LastProbe.SuspiciousEmpty, world.state()?.lastProbe)
        assertEquals(identity, world.state()?.rootIdentity)
        assertEquals(listOf("source_suspicious_empty:job-1:docs"), world.notes().map { it.key })

        world.write("a")
        val next = world.run()
        assertEquals(listOf("b"), world.deletions(next))
        assertEquals(emptyList<String>(), world.notes().map { it.key })
    }

    @Test
    fun aRootReplacedDuringTheScanGivesNeitherDeletionsNorBaseline() {
        val world = phone("a", "b").apply { backUp() }
        world.delete("a")
        world.files.duringNextListing("primary", "Docs") {
            world.files.delete("primary", "Docs")
            world.write("z")
        }

        val run = world.run()

        assertNull(run.outcome.deletions)
        assertEquals(false, run.outcome.result.complete)
        assertEquals(BaselineState.None, world.state()?.baseline)
        assertEquals(false, world.state()?.lastScanComplete)
    }

    @Test
    fun aLastProbeThatFailsLeavesTheScanIncomplete() {
        val world = phone("a", "b").apply { backUp() }
        world.files.duringNextListing("primary", "Docs") { world.scan.memory.failProbe = true }

        val run = world.run()

        assertNull(run.outcome.deletions)
        assertEquals(false, run.outcome.result.complete)
        assertEquals(true, run.outcome.voided)
    }

    @Test
    fun aVolumeRebuiltDuringTheScanLeavesItIncomplete() {
        val world = gallery().apply { backUp() }
        world.files.duringNextListing(SD, "DCIM") { world.files.rebuildMediaStore(PRIMARY) }

        val run = world.run()

        assertEquals(false, run.outcome.result.complete)
        assertEquals(true, run.outcome.voided)
    }

    @Test
    fun aPermissionRevokedDuringTheScanGivesNoDeletions() {
        val world = phone("a", "b").apply { backUp() }
        world.delete("a")
        world.files.duringNextListing("primary", "Docs") { world.scan.memory.accessGranted = false }

        val run = world.run()

        assertNull(run.outcome.deletions)
        assertEquals(AccessState.Lost, world.state()?.accessState)
        assertEquals(BaselineState.Established, world.state()?.baseline)
    }

    @Test
    fun keepModeNeverDeletes() {
        val world = phone("a", "b").apply { deleteMode = DeleteMode.KEEP }
        world.backUp()
        world.delete("a")

        val run = world.run()

        assertEquals(BaselineState.Established, world.state()?.baseline)
        assertNull(run.outcome.deletions)
    }

    @Test
    fun anotherClientPathStartsWithoutBaseline() {
        val world = phone("a", "b").apply { backUp() }
        world.files.write("primary", "Other/c", "c".toByteArray(), world.scan.t0)
        world.source = world.source.copy(clientPath = InMemorySourceReader.folder("primary", "Other").clientPath)

        val run = world.run()

        assertEquals(emptyList<String>(), world.deletions(run))
        assertNull(world.entry("a"))
        assertEquals(world.source.clientPath, world.state()?.clientPath)
        assertEquals(BaselineState.Established, world.state()?.baseline)
    }

    @Test
    fun anotherDeviceRootStartsWithoutBaseline() {
        val world = phone("a", "b").apply { backUp() }
        world.delete("a")
        world.deviceRoot = "node-2"

        val run = world.run()

        assertEquals(emptyList<String>(), world.deletions(run))
        assertNull(world.entry("a"))
        assertEquals("node-2", world.state()?.deviceRootNodeId)
    }

    @Test
    fun aSourceThatLeftTheJobIsForgottenWithoutDeletions() {
        val world = phone("a").apply { backUp() }
        world.source = world.source.copy(name = "renamed")

        world.run()

        assertNull(world.state())
        assertNull(world.entry("a"))
    }

    @Test
    fun aFileThatOnlyChangedItsCaseIsNotDeleted() {
        val world = phone("Photo.jpg", "b").apply { backUp() }
        world.delete("Photo.jpg")
        world.write("photo.jpg", "Photo.jpg")

        val run = world.run()

        assertNotNull(run.outcome.deletions)
        assertEquals(emptyList<String>(), world.deletions(run))
        assertNull(world.entry("Photo.jpg"))
    }

    @Test
    fun aFileWhoseNameChangedItsUnicodeFormIsForgottenAndNotDeleted() {
        val composed = "caf\u00e9.jpg"
        val decomposed = "cafe\u0301.jpg"
        val world = phone(composed, "b").apply { backUp() }
        world.delete(composed)
        world.write(decomposed)

        val run = world.run()

        assertEquals(emptyList<String>(), world.deletions(run))
        assertNull(world.entry(composed))
    }

    @Test
    fun aSingleDocumentIsNeverDeleted() {
        val world = PhoneWorld().apply {
            write("a")
            source = source.copy(clientPath = InMemorySourceReader.document("primary", "Docs/a").clientPath)
        }
        world.backUp()
        assertEquals(SourceStateKind.SafDocument, world.state()?.kind)
        assertNull(world.run().outcome.deletions)

        world.delete("a")
        val run = world.run()

        assertEquals(listOf(ClientIssueCodes.SOURCE_NOT_FOUND), run.codes)
        assertNull(run.outcome.deletions)
        assertEquals(IndexState.Confirmed, world.entry("a")?.state)
    }

    // The check just before each batch.

    @Test
    fun aFileThatReappearsBeforeTheBatchIsNotSent() {
        val world = phone("a", "b", "sub/c", "sub/d").apply { backUp() }
        world.delete("a")
        world.delete("sub/c")
        val run = world.run()
        world.write("a")

        assertEquals(listOf("sub/c"), world.deletions(run))
    }

    @Test
    fun aCardEjectedBeforeTheBatchLeavesEveryCandidateInTheIndex() {
        val world = phone(*Array(31) { "f$it" }).apply { backUp() }
        repeat(30) { world.delete("f$it") }
        val run = world.run()
        assertNotNull(run.outcome.deletions)
        world.files.unmount("primary")

        assertEquals(emptyList<String>(), world.deletions(run))
        assertEquals(IndexState.Confirmed, world.entry("f0")?.state)
    }

    @Test
    fun deletionsComeInBatchesOfBoundedSize() {
        val world = phone(*Array(11) { "f%02d".format(it) }).apply {
            scan.settings = ScanSettings(batchSize = 4)
            backUp()
        }
        repeat(10) { world.delete("f%02d".format(it)) }

        val batches = world.batches(world.run())

        assertEquals(10, batches.flatten().toSet().size)
        assertTrue(batches.all { it.size <= 4 })
    }

    @Test
    fun aNameWithoutAnAnswerIsNotSent() {
        val world = phone("a", "b").apply { backUp() }
        world.delete("a")
        val run = world.run()
        val scope = run.outcome.deletions!!
        val silent = object : SourceReader by scope.reader {
            override suspend fun confirmMissing(
                source: SourceRef,
                folder: String,
                names: Set<String>,
                probe: ProbeCache,
            ) = emptyMap<String, MissingCheck>()
        }

        val batch = runBlocking {
            world.scan.withPermit { DeletionDetector(world.scan.gate).nextBatch(scope.copy(reader = silent), it, null) }
        }

        assertEquals(emptyList<String>(), batch.paths)
    }

    @Test
    fun whatTheFiltersExcludeIsForgottenAndNotDeleted() {
        val world = phone("a.jpg", "b.tmp", "sub/c").apply { backUp() }
        world.scan.filters = AgentFilters(emptyList(), listOf("*.tmp", "sub/"), null, false)

        val run = world.run()

        assertEquals(emptyList<String>(), world.deletions(run))
        assertNull(world.entry("b.tmp"))
        assertNull(world.entry("sub/c"))
    }

    // MediaStore, volume by volume.

    @Test
    fun aDeletedPhotoOfEitherVolumeIsADeletion() {
        val world = gallery().apply { backUp() }
        world.files.delete(PRIMARY, "DCIM/p0.jpg")
        world.files.delete(SD, "DCIM/s0.jpg")

        val run = world.run()

        assertEquals(SourceStateKind.MediaStore, world.state()?.kind)
        assertEquals(setOf(PRIMARY, SD), world.state()?.rootIdentity?.volumes?.keys)
        assertEquals(listOf("interno/DCIM/p0.jpg", "sd-$SD/DCIM/s0.jpg"), world.deletions(run))
    }

    @Test
    fun anAbsentCardIsNotADeletionAndDoesNotStopTheOtherVolume() {
        val world = gallery(card = 800).apply { backUp() }
        world.files.delete(PRIMARY, "DCIM/p0.jpg")
        world.files.unmount(SD)

        val run = world.run()

        assertEquals(listOf("interno/DCIM/p0.jpg"), world.deletions(run))
        assertEquals(setOf(PRIMARY, SD), world.state()?.rootIdentity?.volumes?.keys)
        assertEquals(IndexState.Confirmed, world.entry("sd-$SD/DCIM/s0.jpg")?.state)

        // Back again, with one photo less: the card still has its baseline.
        world.files.mount(SD)
        world.files.delete(SD, "DCIM/s1.jpg")
        assertEquals(listOf("interno/DCIM/p0.jpg", "sd-$SD/DCIM/s1.jpg"), world.deletions(world.run()))
    }

    @Test
    fun aRebuiltMediaStoreVolumeDeletesNothingAndRebuildsItsBaseline() {
        val world = gallery(primary = 60).apply { backUp() }
        val before = world.state()?.rootIdentity?.volumes.orEmpty()
        world.files.delete(SD, "DCIM/s0.jpg")
        world.files.rebuildMediaStore(PRIMARY)
        for (i in 50 until 60) world.photo(PRIMARY, "DCIM/p$i.jpg")

        val run = world.run()

        assertEquals(listOf(ClientIssueCodes.SOURCE_CHANGED), run.codes)
        assertEquals(listOf("sd-$SD/DCIM/s0.jpg"), world.deletions(run))
        assertTrue(world.state()?.rootIdentity?.volumes?.get(PRIMARY) != before[PRIMARY])
        assertNull(world.entry("interno/DCIM/p0.jpg"))
        assertNotNull(world.entry("interno/DCIM/p55.jpg"))
        assertEquals(listOf("sd-$SD/DCIM/s0.jpg"), world.deletions(world.run()))
    }

    @Test
    fun aRemovedCardDoesNotStopTheCopyAfterTheOtherVolumeWasRebuilt() {
        val world = gallery().apply { backUp() }
        world.files.unmount(SD)
        world.files.rebuildMediaStore(PRIMARY)
        world.photo(PRIMARY, "DCIM/first.jpg")
        world.backUp()
        world.photo(PRIMARY, "DCIM/second.jpg")

        val run = world.run()

        assertEquals(listOf("interno/DCIM/second.jpg"), run.sink.candidates.map { it.relativePath })
        assertEquals(emptyList<String>(), run.codes)
        assertEquals(emptyList<String>(), world.deletions(run))
    }

    @Test
    fun partialPhotoAccessCopiesWhatIsVisibleAndDeletesNothing() {
        val world = gallery(primary = 300, card = 0).apply { backUp() }
        val identity = world.state()?.rootIdentity
        repeat(298) { world.files.hideFromIndex(PRIMARY, "DCIM/p$it.jpg") }
        world.photo(PRIMARY, "DCIM/new.jpg")
        world.media!!.partialAccess = true

        val run = world.run()

        assertEquals(listOf("interno/DCIM/new.jpg"), run.sink.candidates.map { it.relativePath })
        assertEquals(listOf(ClientIssueCodes.CLIENT_SOURCE_ACCESS_LOST), run.codes)
        assertNull(run.outcome.deletions)
        assertEquals(AccessState.Partial, world.state()?.accessState)
        assertEquals(identity, world.state()?.rootIdentity)
    }

    @Test
    fun anEmptiedVolumeIsSuspiciousAndTheOtherOneGoesOn() {
        val world = gallery().apply { backUp() }
        repeat(3) { world.files.delete(SD, "DCIM/s$it.jpg") }
        world.files.delete(PRIMARY, "DCIM/p0.jpg")

        val run = world.run()

        assertEquals(listOf(ClientIssueCodes.SOURCE_SUSPICIOUS_EMPTY), run.codes)
        assertEquals(listOf("interno/DCIM/p0.jpg"), world.deletions(run))
        assertEquals(setOf(PRIMARY, SD), world.state()?.rootIdentity?.volumes?.keys)
    }

    @Test
    fun aVolumeUnmountedBeforeTheBatchIsNotSent() {
        val world = gallery().apply { backUp() }
        world.files.delete(PRIMARY, "DCIM/p0.jpg")
        world.files.delete(SD, "DCIM/s0.jpg")
        val run = world.run()
        world.files.unmount(SD)

        assertEquals(listOf("interno/DCIM/p0.jpg"), world.deletions(run))
    }

    @Test
    fun aCardEjectedDuringTheScanGivesNoDeletionsOfItsOwn() {
        val world = gallery().apply { backUp() }
        world.files.delete(PRIMARY, "DCIM/p0.jpg")
        world.files.delete(SD, "DCIM/s0.jpg")
        world.files.duringNextListing(SD, "DCIM") { world.files.unmount(SD) }

        val run = world.run()
        world.files.mount(SD)

        assertEquals(listOf("interno/DCIM/p0.jpg"), world.deletions(run))
    }

    @Test
    fun withoutReadingByPathNothingIsSent() {
        val world = gallery().apply { backUp() }
        world.media!!.directFileAccess = false
        world.files.delete(PRIMARY, "DCIM/p0.jpg")

        val run = world.run()

        assertNotNull(run.outcome.deletions)
        assertEquals(emptyList<String>(), world.deletions(run))
        assertEquals(IndexState.Confirmed, world.entry("interno/DCIM/p0.jpg")?.state)
    }
}
