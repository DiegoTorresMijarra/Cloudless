package app.devicecloud.engine.scan

import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.flow.asFlow
import app.devicecloud.engine.platform.BaselineState
import app.devicecloud.engine.platform.EntryType
import app.devicecloud.engine.platform.IndexState
import app.devicecloud.engine.platform.ReadHandle
import app.devicecloud.engine.platform.SourceEntry
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.SourceRef
import app.devicecloud.engine.platform.SourceState
import app.devicecloud.engine.platform.SourceStateKind
import app.devicecloud.engine.platform.contract.ListingFailure
import app.devicecloud.engine.platform.fakes.InMemorySourceReader
import app.devicecloud.engine.protocol.v1.AgentFilters
import app.devicecloud.engine.protocol.v1.AgentJobSource
import app.devicecloud.engine.protocol.v1.ClientIssueCodes
import java.io.ByteArrayInputStream
import java.io.IOException
import java.io.InputStream
import java.time.Duration
import java.time.Instant
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.flow
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class ScanEngineTest {
    private val world = ScanWorld()

    private fun issue(path: String?, code: String) = ScanIssue(path, code)

    // Scenario 1
    @Test
    fun onlyTheChangedFilesAreReadAndHashed() {
        repeat(1000) { world.write("f$it.txt"); world.index("f$it.txt") }
        world.write("f3.txt", "longer than before")
        world.write("f7.txt", "f7.txt", world.t0.plusMillis(1))

        val (result, sink) = world.scan()

        assertEquals(setOf("f3.txt", "f7.txt"), sink.paths)
        assertEquals(setOf("f3.txt", "f7.txt"), world.reader.opened.toSet())
        val f3 = sink.candidates.single { it.relativePath == "f3.txt" }
        assertEquals(sha("longer than before".toByteArray()), f3.sha256)
        assertEquals(18L, f3.size)
        // Same date and other content: the provider's date does not tell the change apart (§4.4).
        assertEquals(world.clock.wallNow(), f3.mtimeUtc)
        val f7 = sink.candidates.single { it.relativePath == "f7.txt" }
        assertEquals(world.t0.plusMillis(1), f7.mtimeUtc)
        assertNull(f7.changeSeenAtUtc)
        assertTrue(result.complete)
        assertEquals(1000L, result.entriesFound)
        assertEquals("scan-1", world.entry("f500.txt")!!.lastSeenScanId)
    }

    @Test
    fun theMtimeIsComparedToTheMillisecond() {
        world.write("a", "a", world.t0.plusNanos(999_999))
        world.index("a")

        assertEquals(emptySet<String>(), world.scan().second.paths)
    }

    @Test
    fun anEntryNotConfirmedIsReadAgain() {
        world.write("a")
        world.index("a", state = IndexState.Pending)

        assertEquals(setOf("a"), world.scan().second.paths)
    }

    // Scenario 2
    @Test
    fun includeIgnoresCaseAndQuestionMarkIsOneCharacter() {
        world.write("img_0001.jpg")
        world.write("IMG_01.JPG")
        world.filters = AgentFilters(listOf("IMG_????.JPG"), emptyList(), null, false)

        assertEquals(setOf("img_0001.jpg"), world.scan().second.paths)
    }

    // Scenario 3
    @Test
    fun anExcludedFolderIsNotListed() {
        world.write("DCIM/a.jpg")
        repeat(5000) { world.write("DCIM/.thumbnails/$it") }
        world.files.failListing("primary", "Docs/DCIM/.thumbnails")
        world.filters = AgentFilters(emptyList(), listOf("DCIM/.thumbnails"), null, false)

        val (result, sink) = world.scan()

        assertEquals(setOf("DCIM/a.jpg"), sink.paths)
        assertEquals(emptyList<ScanIssue>(), sink.issues)
        assertTrue(result.complete)
        assertEquals(1L, result.entriesFound)
    }

    @Test
    fun whatANewFilterExcludesIsForgottenFromTheIndex() {
        for (path in listOf("keep.txt", "old/a.txt", "b.log", "big.txt")) {
            world.write(path, if (path == "big.txt") "0123456789" else path)
            world.index(path, if (path == "big.txt") "0123456789" else path)
        }
        world.index("gone.txt")
        world.filters = AgentFilters(emptyList(), listOf("old", "*.log"), 9, false)

        val (_, sink) = world.scan()

        assertNull(world.entry("old/a.txt"))
        assertNull(world.entry("b.log"))
        assertNull(world.entry("big.txt"))
        assertEquals("scan-1", world.entry("keep.txt")!!.lastSeenScanId)
        // Not seen and not excluded: it stays, for the deletion step to judge.
        assertEquals("old", world.entry("gone.txt")!!.lastSeenScanId)
        assertEquals(emptyList<ScanIssue>(), sink.issues)
    }

    @Test
    fun theAppNeverBacksItselfUpThroughADirectPath() {
        val entries = listOf(
            "Android/data/APP.devicecloud.android/x",
            "android/media/app.devicecloud.android/y",
            "Android/media/app.other/z",
        )
        val path = PathReader(entries)
        val source = AgentJobSource("docs", "/storage/emulated/0", null)

        val (_, sink) = world.scan(reader = path, source = source)

        assertEquals(setOf("Android/media/app.other/z"), sink.paths)
    }

    @Test
    fun theAppFolderIsAlsoRecognisedWhenItIsPartOfTheRoot() {
        val source = AgentJobSource("docs", "/storage/emulated/0/Android/media/app.devicecloud.android", null)

        val (_, sink) = world.scan(reader = PathReader(listOf("y")), source = source)

        assertEquals(emptySet<String>(), sink.paths)
    }

    // Scenario 4
    @Test
    fun aFileThatKeepsChangingIsSkippedAfterThreeAttempts() {
        world.write("video.mp4", "a")
        var writes = 0
        world.reader.onOpen = { path, handle ->
            world.write(path, "a".repeat(1 + ++writes), world.t0.plusSeconds(writes.toLong()))
            handle
        }

        val (result, sink) = world.scan()

        assertEquals(emptySet<String>(), sink.paths)
        assertEquals(listOf(issue("video.mp4", ClientIssueCodes.FILE_CHANGING)), sink.issues)
        // One open to read and one to compare, per attempt.
        assertEquals(6, world.reader.opened.size)
        assertTrue(result.complete)
    }

    @Test
    fun aFileThatSettlesIsSentWithWhatWasRead() {
        world.write("a", "one")
        var changed = false
        world.reader.onOpen = { path, handle ->
            if (!changed) {
                changed = true
                world.write(path, "three", world.t0.plusSeconds(1))
            }
            handle
        }

        val candidate = world.scan().second.candidates.single()

        assertEquals(5L, candidate.size)
        assertEquals(sha("three".toByteArray()), candidate.sha256)
        assertEquals(world.t0.plusSeconds(1), candidate.mtimeUtc)
    }

    // Scenario 5
    @Test
    fun aFileThatCannotBeOpenedDoesNotStopTheScan() {
        world.write("a")
        world.write("b")
        world.write("c")
        world.reader.onOpen = { path, handle ->
            when (path) {
                "a" -> throw SecurityException("denied")
                "b" -> ReadHandle(failing(), handle.size, handle.mtimeUtc)
                else -> handle
            }
        }

        val (result, sink) = world.scan()

        assertEquals(setOf("c"), sink.paths)
        assertEquals(
            setOf(issue("a", ClientIssueCodes.UNREADABLE), issue("b", ClientIssueCodes.UNREADABLE)),
            sink.issues.toSet(),
        )
        assertTrue(result.complete)
    }

    // Scenario 6
    @Test
    fun aToBToAWithAFixedMtimeGivesGrowingDates() {
        world.write("x", "A")
        val sent = mutableListOf<ScanCandidate>()
        fun run() {
            world.clock.advance(Duration.ofHours(1))
            val (_, sink) = world.scan()
            sent += sink.candidates
            world.confirm(sink)
        }
        run()
        // The first change is noticed by the size: from then on the date of the provider is not trusted.
        world.write("x", "BB")
        run()
        val secondRunAt = world.clock.wallNow()
        world.write("x", "A")
        run()
        val thirdRunAt = world.clock.wallNow()

        assertEquals(listOf(world.t0, secondRunAt, thirdRunAt), sent.map { it.mtimeUtc })
        assertEquals(listOf(world.t0, world.t0, world.t0), sent.map { it.sourceMtimeUtc })
        assertEquals(sha("A".toByteArray()), sent.last().sha256)

        // Same size from here on: it is read although size and mtime match, and the stored date goes again.
        world.clock.advance(Duration.ofHours(1))
        world.write("x", "C")
        assertEquals(world.clock.wallNow(), world.scan().second.candidates.single().mtimeUtc)
    }

    @Test
    fun withoutMtimeTheFirstDateIsTheEpochAndAChangeGetsTheDateItWasSeen() {
        val reader = PathReader(listOf("x"), mtime = null)
        val source = AgentJobSource("docs", "/storage/emulated/0/Docs", null)
        val first = world.scan(reader = reader, source = source).second
        world.confirm(first)
        world.clock.advance(Duration.ofHours(1))

        val again = world.scan(reader = reader, source = source).second

        for (candidate in listOf(first.candidates.single(), again.candidates.single())) {
            assertEquals(Instant.EPOCH, candidate.mtimeUtc)
            assertNull(candidate.sourceMtimeUtc)
            assertNull(candidate.changeSeenAtUtc)
        }
        assertEquals(2, reader.reads)

        reader.text = "changed"
        world.clock.advance(Duration.ofHours(1))
        val seenAt = world.clock.wallNow()
        val changed = world.scan(reader = reader, source = source).second
        assertEquals(seenAt, changed.candidates.single().mtimeUtc)
        assertEquals(seenAt, changed.candidates.single().changeSeenAtUtc)

        world.confirm(changed)
        world.clock.advance(Duration.ofHours(1))
        assertEquals(seenAt, world.scan(reader = reader, source = source).second.candidates.single().mtimeUtc)
    }

    // Scenario 7
    @Test
    fun aSizeColumnThatDoesNotMatchTheBytesEndsInFileChanging() {
        val reader = PathReader(listOf("x"), column = 1000, text = "a".repeat(1200))

        val (_, sink) = world.scan(reader = reader, source = AgentJobSource("docs", "/storage/emulated/0/Docs", null))

        assertEquals(emptySet<String>(), sink.paths)
        assertEquals(listOf(issue("x", ClientIssueCodes.FILE_CHANGING)), sink.issues)
        assertEquals(3, reader.reads)
    }

    // Scenario 8
    @Test
    fun aFileOverTheServerLimitIsNotRead() {
        world.write("big", "0123456789")
        world.index("big", "0123456789")
        world.limits = limits(maxFileBytes = 9)

        val (result, sink) = world.scan()

        assertEquals(listOf(issue("big", ClientIssueCodes.TOO_LARGE)), sink.issues)
        assertEquals(emptyList<String>(), world.reader.opened)
        assertNull(world.entry("big"))
        assertTrue(result.complete)
    }

    @Test
    fun longPathsAndInvalidNamesAreSkipped() {
        val names = listOf("ok", "a\u0001b", "x".repeat(256), "d/e/f", "abcdefghij", "n/..", "lone\uD800")
        world.limits = limits(chars = 9, segments = 2)
        val long = "y".repeat(10)
        world.index(long)

        val (result, sink) = world.scan(
            reader = PathReader(names + long),
            source = AgentJobSource("docs", "/storage/emulated/0/Docs", null),
        )

        assertEquals(setOf("ok"), sink.paths)
        assertEquals(
            setOf(
                issue("a\u0001b", ClientIssueCodes.INVALID_NAME),
                issue("x".repeat(256), ClientIssueCodes.INVALID_NAME),
                issue("n/..", ClientIssueCodes.INVALID_NAME),
                issue("lone\uD800", ClientIssueCodes.INVALID_NAME),
                issue("d/e/f", ClientIssueCodes.PATH_TOO_LONG),
                issue("abcdefghij", ClientIssueCodes.PATH_TOO_LONG),
                issue(long, ClientIssueCodes.PATH_TOO_LONG),
            ),
            sink.issues.toSet(),
        )
        assertNull(world.entry(long))
        assertTrue(result.complete)
    }

    @Test
    fun linksAndVirtualDocumentsAreSkipped() {
        val reader = PathReader(listOf("link", "cloud"), shape = {
            if (it.relativePath == "link") it.copy(type = EntryType.Symlink) else it.copy(virtual = true)
        })

        val (result, sink) = world.scan(reader = reader, source = AgentJobSource("docs", "/storage/emulated/0/Docs", null))

        assertEquals(
            setOf(
                issue("link", ClientIssueCodes.SYMLINK_SKIPPED),
                issue("cloud", ClientIssueCodes.CLOUD_PLACEHOLDER_SKIPPED),
            ),
            sink.issues.toSet(),
        )
        assertEquals(0, reader.reads)
        assertTrue(result.complete)
    }

    @Test
    fun aSingleDocumentGivesOneEntryWithItsName() {
        world.write("report.pdf")

        val (result, sink) = world.scan(
            source = AgentJobSource("docs", InMemorySourceReader.document("primary", "Docs/report.pdf").clientPath, null),
        )

        assertEquals(setOf("report.pdf"), sink.paths)
        assertTrue(result.complete)
    }

    @Test
    fun anUnreadableFolderLeavesTheScanIncomplete() {
        world.write("a")
        world.write("sub/b")
        world.index("sub/b")
        world.files.failListing("primary", "Docs/sub", ListingFailure.SecurityError)
        sourceState(complete = true)

        val (result, sink) = world.scan()

        assertFalse(result.complete)
        assertEquals(listOf(issue("sub", ClientIssueCodes.UNREADABLE)), sink.issues)
        assertEquals("old", world.entry("sub/b")!!.lastSeenScanId)
        assertFalse(state().lastScanComplete)
        assertEquals(BaselineState.None, state().baseline)
    }

    @Test
    fun aCompleteScanIsRecordedInTheSourceState() {
        world.write("a")
        sourceState(complete = false)

        assertTrue(world.scan().first.complete)

        assertTrue(state().lastScanComplete)
        assertEquals(world.clock.wallNow(), state().lastScanAt)
        // Setting the baseline is not the scan's job.
        assertEquals(BaselineState.None, state().baseline)
    }

    @Test
    fun aFailingEnumerationLeavesTheScanIncomplete() {
        sourceState(complete = true)
        val failing = object : SourceReader by world.memory {
            override fun enumerate(source: SourceRef, descend: (String) -> Boolean): Flow<SourceEntry> = flow {
                emit(SourceEntry("gone", 1, world.t0))
                throw IOException("cursor died")
            }
        }
        world.write("gone", "g")

        val (result, sink) = world.scan(reader = failing)

        assertFalse(result.complete)
        assertTrue(issue(null, ClientIssueCodes.UNREADABLE) in sink.issues)
        assertFalse(state().lastScanComplete)
    }

    @Test
    fun aFailureOfTheSinkIsNotSwallowed() {
        world.write("a")
        val sink = object : ScanSink {
            override suspend fun candidate(candidate: ScanCandidate) = throw IOException("disk full")

            override suspend fun issue(issue: ScanIssue) = Unit
        }

        val failure = runCatching {
            runBlocking {
                val source = AgentJobSource("docs", InMemorySourceReader.folder("primary", "Docs").clientPath, null)
                world.withPermit {
                    world.engine().scan(ScanRequest(aJob(source), source, world.reader, "s", limits()), it, sink)
                }
            }
        }.exceptionOrNull()

        assertEquals("disk full", failure?.message)
    }

    @Test
    fun stoppingInTheMiddleOfAHashEndsTheScan() {
        world.settings = ScanSettings(bufferBytes = 4)
        world.write("a", "0123456789")
        world.write("b")
        world.index("gone")
        sourceState(complete = true)
        var reads = 0
        world.reader.onOpen = { _, handle ->
            ReadHandle(object : InputStream() {
                override fun read(): Int = handle.stream.read()

                override fun read(buffer: ByteArray, off: Int, len: Int): Int {
                    reads++
                    world.stop.stop()
                    return handle.stream.read(buffer, off, len)
                }
            }, handle.size, handle.mtimeUtc)
        }

        val (result, sink) = world.scan()

        assertEquals(1, reads)
        assertTrue(result.stopped)
        assertFalse(result.complete)
        assertEquals(emptySet<String>(), sink.paths)
        assertEquals(emptyList<ScanIssue>(), sink.issues)
        assertFalse(state().lastScanComplete)
        assertNotNull(world.entry("gone"))
    }

    @Test
    fun aLostLeaseStopsTheScanWithoutWritingAnythingElse() {
        world.write("a", "new content")
        world.write("b")
        world.index("a")
        world.index("b")
        sourceState(complete = true)
        world.reader.onOpen = { _, handle ->
            world.store.transaction { putRunLease(null) }
            handle
        }

        val (result, _) = world.scan()

        assertTrue(result.stopped)
        assertFalse(result.complete)
        assertEquals("old", world.entry("a")!!.lastSeenScanId)
        assertEquals("old", world.entry("b")!!.lastSeenScanId)
        assertFalse(state().lastScanComplete)
    }

    @Test
    fun aHundredThousandFilesAreProcessedInBatches() {
        var listed = 0
        var listedAtFirstCandidate = 0
        val huge = object : SourceReader by world.memory {
            override fun enumerate(source: SourceRef, descend: (String) -> Boolean): Flow<SourceEntry> = flow {
                repeat(100_000) {
                    listed++
                    // Only the first one needs reading.
                    emit(SourceEntry("f$it", if (it == 0) 1 else 2_000, world.t0))
                }
            }
        }
        world.limits = limits(maxFileBytes = 1_000)
        world.write("f0", "z")
        var candidates = 0
        val sink = object : ScanSink {
            override suspend fun candidate(candidate: ScanCandidate) {
                candidates++
                listedAtFirstCandidate = listed
            }

            override suspend fun issue(issue: ScanIssue) = Unit
        }

        val result = runBlocking {
            val source = AgentJobSource("docs", InMemorySourceReader.folder("primary", "Docs").clientPath, null)
            world.withPermit { world.engine().scan(ScanRequest(aJob(source), source, huge, "s", world.limits), it, sink) }
        }

        assertEquals(1, candidates)
        assertEquals(100_000L, result.entriesFound)
        assertTrue("listed $listedAtFirstCandidate", listedAtFirstCandidate in 1..500)
    }

    private fun undecodableIn(folder: String) = PathReader(listOf("undecodable", "a.txt")) {
        if (it.relativePath == "undecodable") SourceEntry(folder, null, null, type = EntryType.UndecodableName) else it
    }

    @Test
    fun aNameThatCannotBeDecodedIsAnInvalidNameAndNotAFileOfItsFolder() {
        sourceState(complete = false)
        val reader = undecodableIn("sub")

        val (_, sink) = world.scan(reader = reader)

        assertEquals(listOf(issue("sub", ClientIssueCodes.INVALID_NAME)), sink.issues)
        assertEquals(setOf("a.txt"), sink.paths)
        assertEquals("only a.txt is read", 1, reader.reads)
        assertTrue(state().lastScanComplete)
    }

    @Test
    fun aNameThatCannotBeDecodedInTheRootHasNoPath() {
        sourceState(complete = false)

        val (_, sink) = world.scan(reader = undecodableIn(""))

        assertEquals(listOf(issue(null, ClientIssueCodes.INVALID_NAME)), sink.issues)
        assertTrue(state().lastScanComplete)
    }

    @Test
    fun aNameThatCannotBeDecodedInAnExcludedFolderSaysNothing() {
        world.filters = AgentFilters(emptyList(), listOf("sub"), null, false)

        val (_, sink) = world.scan(reader = undecodableIn("sub"))

        assertEquals(emptyList<ScanIssue>(), sink.issues)
    }

    @Test
    fun theDefaultListingHidesWhatARefusedFolderHolds() {
        val names = listOf(
            SourceEntry("sub", null, null, type = EntryType.UndecodableName),
            SourceEntry("sub", null, null, type = EntryType.UnreadableDirectory),
            SourceEntry("sub", 1, world.t0),
        )
        val reader = object : SourceReader by world.memory {
            override fun enumerate(source: SourceRef): Flow<SourceEntry> = names.asFlow()

            override fun enumerate(source: SourceRef, descend: (String) -> Boolean): Flow<SourceEntry> =
                super<SourceReader>.enumerate(source, descend)
        }

        val found = runBlocking { reader.enumerate(InMemorySourceReader.folder("primary", "Docs")) { it != "sub" }.toList() }

        // Only the file called `sub` is left: it is not inside the refused folder.
        assertEquals(listOf(names.last()), found)
    }

    private fun sourceState(complete: Boolean) = runBlocking {
        world.store.transaction {
            putSourceState(
                SourceState(
                    "job-1", 0, "docs", "mem-tree://primary/Docs", SourceStateKind.SafTree, "node-1", null,
                    BaselineState.None, app.devicecloud.engine.platform.AccessState.Ok, null, complete, null,
                    false, null, 0,
                ),
            )
        }
    }

    private fun state() = runBlocking { world.store.transaction { sourceStates("job-1") } }.single()

    private fun failing() = object : InputStream() {
        override fun read(): Int = throw IOException("Injected")
    }

    /** A direct path source whose entries all hold [text]; [column] is the size the provider claims. */
    private inner class PathReader(
        private val names: List<String>,
        private val mtime: java.time.Instant? = world.t0,
        var text: String = "content",
        private val column: Long? = null,
        private val shape: (SourceEntry) -> SourceEntry = { it },
    ) : SourceReader by world.memory {
        var reads = 0

        private fun size() = column ?: text.toByteArray().size.toLong()

        override val kind = app.devicecloud.engine.platform.SourceKind.Path

        override fun enumerate(source: SourceRef, descend: (String) -> Boolean): Flow<SourceEntry> = flow {
            names.forEach { emit(shape(SourceEntry(it, size(), mtime))) }
        }

        override suspend fun openRead(source: SourceRef, relativePath: String): ReadHandle {
            val bytes = text.toByteArray()
            val stream = object : ByteArrayInputStream(bytes) {
                private var counted = false

                override fun read(b: ByteArray, off: Int, len: Int): Int {
                    if (!counted) reads++
                    counted = true
                    return super.read(b, off, len)
                }
            }
            return ReadHandle(stream, size(), mtime)
        }
    }
}
