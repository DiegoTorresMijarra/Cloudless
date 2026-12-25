package app.devicecloud.engine.platform.contract

import app.devicecloud.engine.platform.EntryType
import app.devicecloud.engine.platform.MissingCheck
import app.devicecloud.engine.platform.ProbeCache
import app.devicecloud.engine.platform.RootIdentity
import app.devicecloud.engine.platform.SourceEntry
import app.devicecloud.engine.platform.SourceKind
import app.devicecloud.engine.platform.SourceProbe
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.SourceRef
import java.io.IOException
import java.text.Normalizer
import java.time.Instant
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test

/** What an adapter may be unable to reproduce in its tests. */
enum class SourceCapability {
    UnmountVolume,
    RevokeAccess,
    PartialAccess,
    ChangeIdentity,
    FailContent,
    FailListing,
    FailProbe,
    DocumentSource,
    HideFromIndex,
    /** A folder that cannot be read during the enumeration. */
    FailScan,
    HiddenEntries,
    SecondVolume,
    PendingEntries,
    /** Files cannot be read by path (API 29 without legacy storage). */
    DirectFileAccess,
    /** Something can happen while a folder is being listed to confirm a deletion. */
    DuringListing,
}

/** How the listing of a folder can fail; each kind of source is tried with all of its own. */
enum class ListingFailure { Exception, NullCursor, NullFileList, ProviderError, ProviderLoading, SecurityError }

/**
 * The only capabilities an adapter may leave out: those that its kind of source does not have. Anything
 * else would hide a condition of rule B2.
 */
private fun admittedOmissions(kind: SourceKind): Set<SourceCapability> = when (kind) {
    SourceKind.MediaStore -> setOf(
        SourceCapability.DocumentSource,
        SourceCapability.FailScan,
        SourceCapability.HiddenEntries,
        SourceCapability.FailContent,
    )
    SourceKind.Saf -> setOf(
        SourceCapability.PartialAccess,
        SourceCapability.HideFromIndex,
        SourceCapability.SecondVolume,
        SourceCapability.PendingEntries,
        SourceCapability.DirectFileAccess,
        SourceCapability.FailContent,
    )
    SourceKind.Path -> admittedOmissions(SourceKind.Saf) + SourceCapability.DocumentSource
}

private fun listingFailures(kind: SourceKind): List<ListingFailure> = when (kind) {
    SourceKind.Saf -> listOf(
        ListingFailure.Exception,
        ListingFailure.NullCursor,
        ListingFailure.ProviderError,
        ListingFailure.ProviderLoading,
        ListingFailure.SecurityError,
    )
    SourceKind.MediaStore -> listOf(
        ListingFailure.Exception,
        ListingFailure.NullCursor,
        ListingFailure.NullFileList,
        ListingFailure.SecurityError,
    )
    SourceKind.Path ->
        listOf(ListingFailure.Exception, ListingFailure.NullFileList, ListingFailure.SecurityError)
}

/**
 * The world behind one folder source (or the media collection), empty at the start. Every path is a
 * protocol relative path of the source. A method whose capability is in [unsupported] is never called.
 */
abstract class SourceReaderHarness {
    abstract val reader: SourceReader
    abstract val source: SourceRef

    /** A `clientPath` of another kind of source. */
    abstract val foreignClientPath: String

    /** Prefix, empty or ending in `/`, of the folder where the suite creates its files. */
    open val base: String get() = ""

    open val unsupported: Map<SourceCapability, String> get() = emptyMap()

    /** A file name of a type that the source lists, for [stem] (which may name folders too). */
    open fun fileName(stem: String): String = "$stem.txt"

    /** Valid content of that type; different texts give different contents. */
    open fun content(text: String): ByteArray = text.toByteArray()

    /** Like [base], in another volume of the same source. Writes and deletes under it go there. */
    open val secondBase: String get() = notDeclared()

    /** Creates or replaces a file, with its parent folders. */
    abstract fun write(path: String, content: ByteArray, mtime: Instant)

    /** Removes a file, or a folder with everything in it. */
    abstract fun delete(path: String)

    /** Removes the root of the source. */
    abstract fun deleteRoot()

    /** The volume that holds [base] disappears. */
    open fun unmountVolume(): Unit = notDeclared()

    open fun revokeAccess(): Unit = notDeclared()

    open fun grantPartialAccessOnly(): Unit = notDeclared()

    /** Same `clientPath`, other root identity (or MediaStore version), with no files. */
    open fun changeIdentity(): Unit = notDeclared()

    /** Reading the content of [path] fails from now on. */
    open fun failContent(path: String): Unit = notDeclared()

    /** The enumeration cannot read the folder [path] (`""` or without trailing `/`) from now on. */
    open fun failScan(path: String, failure: ListingFailure): Unit = notDeclared()

    /** The listing of [path] used to confirm a deletion fails from now on. */
    open fun failListing(path: String, failure: ListingFailure): Unit = notDeclared()

    open fun mountSecondVolume(): Unit = notDeclared()

    open fun unmountSecondVolume(): Unit = notDeclared()

    /** New MediaStore version of the second volume, with no files. */
    open fun changeSecondVolumeIdentity(): Unit = notDeclared()

    /** [path] is being written: the index has it as pending and the disk under a `.pending-` name. */
    open fun makePending(path: String): Unit = notDeclared()

    open fun loseDirectFileAccess(): Unit = notDeclared()

    /** Examining the root fails from now on. */
    open fun failProbe(): Unit = notDeclared()

    /** Runs [action] once, after the next listing of [path] has been read and before it is returned. */
    open fun duringNextListing(path: String, action: () -> Unit): Unit = notDeclared()

    /** Removes the document of [documentSource]. */
    open fun deleteDocument(): Unit = notDeclared()

    /** A source that is a single document, holding the file [name]. */
    open fun documentSource(name: String, content: ByteArray): SourceRef = notDeclared()

    /** The index of the provider forgets the file, which stays on disk. */
    open fun hideFromIndex(path: String): Unit = notDeclared()

    private fun notDeclared(): Nothing = error("Declare the capability in `unsupported` or implement it")
}

/** Contract of [SourceReader], with rule B2 of app-android.md §4.5. */
abstract class SourceReaderContract {
    protected abstract fun newHarness(): SourceReaderHarness

    private lateinit var harness: SourceReaderHarness
    private val reader get() = harness.reader
    private val source get() = harness.source
    private val mtime = Instant.parse("2026-03-04T05:06:07Z")

    @Before
    fun createHarness() {
        harness = newHarness()
    }

    private fun need(vararg capability: SourceCapability) = requireSimulable(harness.unsupported, *capability)

    private fun path(name: String) = harness.base + name

    private fun file(stem: String) = path(harness.fileName(stem))

    private fun write(stem: String, text: String = stem) = harness.write(file(stem), harness.content(text), mtime)

    private fun deleteFile(stem: String) = harness.delete(file(stem))

    private fun entries(ref: SourceRef = source): List<SourceEntry> = runBlocking { reader.enumerate(ref).toList() }

    private fun files() = entries().filter { it.type == EntryType.File }.map { it.relativePath }.toSet()

    @Test
    fun whatIsUnderARefusedFolderIsNotListed() {
        write("kept/a")
        write("refused/b")
        val refused = path("refused")

        val listed = runBlocking { reader.enumerate(source) { it != refused }.toList() }.map { it.relativePath }

        assertEquals(listOf(file("kept/a")), listed)
    }

    private fun probe(baseline: RootIdentity? = null, ref: SourceRef = source) =
        runBlocking { reader.probe(ref, baseline) }

    private fun identity(ref: SourceRef = source): RootIdentity {
        val probe = probe(ref = ref)
        assertTrue("expected Ok but was $probe", probe is SourceProbe.Ok)
        return (probe as SourceProbe.Ok).identity
    }

    private fun baselineCache(ref: SourceRef = source) = ProbeCache(mapOf(ref to identity(ref)))

    /** Result for one protocol path, asked as a group of one. */
    private fun checkPath(relativePath: String, cache: ProbeCache, ref: SourceRef = source): MissingCheck {
        val name = relativePath.substringAfterLast('/')
        val folder = relativePath.substringBeforeLast('/', "")
        return runBlocking { reader.confirmMissing(ref, folder, setOf(name), cache) }.getValue(name)
    }

    private fun check(stem: String, cache: ProbeCache) = checkPath(file(stem), cache)

    private fun unreadableRoot(entries: List<SourceEntry>) =
        entries.any { it.type == EntryType.UnreadableDirectory && it.relativePath == "" }

    private fun forEveryListingFailure(body: (ListingFailure) -> Unit) {
        for (failure in listingFailures(reader.kind)) {
            createHarness()
            body(failure)
        }
    }

    private fun assertVolumeGone(probe: SourceProbe) {
        if (reader.kind == SourceKind.MediaStore) {
            val gone = probe is SourceProbe.NotFound ||
                (probe is SourceProbe.Ok && probe.absentVolumes.isNotEmpty())
            assertTrue("expected the volume to be absent but was $probe", gone)
        } else {
            assertEquals(SourceProbe.NotFound, probe)
        }
    }

    @Test
    fun everySkippedCapabilityHasAReason() {
        harness.unsupported.forEach { (capability, reason) ->
            assertTrue("$capability without reason", reason.isNotBlank())
        }
    }

    @Test
    fun onlyWhatItsKindLacksIsSkipped() {
        val hidden = harness.unsupported.keys - admittedOmissions(reader.kind)

        assertEquals("capabilities that may not be skipped", emptySet<SourceCapability>(), hidden)
    }

    @Test
    fun acceptsItsClientPathOnly() {
        assertTrue(reader.accepts(source.clientPath))
        assertFalse(reader.accepts(harness.foreignClientPath))
    }

    @Test
    fun probeOfAnAccessibleSourceIsOkAndItsIdentityStable() {
        write("a")
        val first = identity()

        assertEquals(first, identity())
        assertTrue(probe(first) is SourceProbe.Ok)
    }

    @Test
    fun enumerateListsNestedFilesWithSizeAndMtime() {
        write("a", "abc")
        write("sub/deeper/b", "hello")

        val found = entries().filter { it.type == EntryType.File }.associateBy { it.relativePath }

        assertEquals(setOf(file("a"), file("sub/deeper/b")), found.keys)
        assertEquals(harness.content("abc").size.toLong(), found.getValue(file("a")).size)
        assertEquals(harness.content("hello").size.toLong(), found.getValue(file("sub/deeper/b")).size)
        assertEquals(mtime, found.getValue(file("a")).mtimeUtc)
    }

    @Test
    fun entriesNameAVolumeOfTheIdentity() {
        write("a")
        val volumes = identity().volumes.keys

        if (reader.kind == SourceKind.MediaStore) {
            assertTrue(entries().all { it.volume in volumes })
        }
    }

    @Test
    fun enumerateMarksHiddenEntries() {
        need(SourceCapability.HiddenEntries)
        write("visible")
        write(".hidden")
        write(".cache/inside")

        val hidden = entries().associate { it.relativePath to it.hidden }

        assertEquals(false, hidden[file("visible")])
        assertEquals(true, hidden[file(".hidden")])
        assertEquals(true, hidden[file(".cache/inside")])
    }

    @Test
    fun enumerateDoesNotReadContent() {
        need(SourceCapability.FailContent)
        write("broken", "12345")
        harness.failContent(file("broken"))

        val entry = entries().single { it.relativePath == file("broken") }

        assertEquals(harness.content("12345").size.toLong(), entry.size)
        assertEquals(mtime, entry.mtimeUtc)
    }

    @Test
    fun openReadGivesContentSizeAndMtime() {
        write("a", "content")
        val expected = harness.content("content")

        runBlocking { reader.openRead(source, file("a")) }.use {
            assertEquals(expected.size.toLong(), it.size)
            assertEquals(mtime, it.mtimeUtc)
            assertArrayEquals(expected, it.stream.readBytes())
        }
    }

    @Test
    fun openReadOfAnAbsentFileThrowsIOException() {
        val failure = runCatching { runBlocking { reader.openRead(source, file("nope")) } }.exceptionOrNull()

        assertTrue("expected IOException but was $failure", failure is IOException)
    }

    @Test
    fun revokedAccessIsAccessLostAndTheScanIncomplete() {
        need(SourceCapability.RevokeAccess)
        write("a")
        val baseline = identity()
        harness.revokeAccess()

        assertEquals(SourceProbe.AccessLost, probe(baseline))
        assertEquals(emptySet<String>(), files())
        assertTrue(unreadableRoot(entries()))
    }

    @Test
    fun accessLostDuringTheEnumerationMakesTheScanIncomplete() {
        need(SourceCapability.RevokeAccess)
        write("a")
        write("sub/b")
        val seen = mutableListOf<SourceEntry>()

        runBlocking {
            reader.enumerate(source).collect {
                if (seen.isEmpty()) harness.revokeAccess()
                seen += it
            }
        }

        assertTrue("expected an unreadable root in $seen", unreadableRoot(seen))
    }

    @Test
    fun unreadableRootMakesTheScanIncomplete() {
        need(SourceCapability.FailScan)
        forEveryListingFailure { failure ->
            write("a")
            harness.failScan(harness.base.removeSuffix("/"), failure)

            val entries = entries()

            assertTrue("$failure: $entries", entries.any { it.type == EntryType.UnreadableDirectory })
            assertEquals("$failure", emptySet<String>(), files())
        }
    }

    @Test
    fun partialAccessIsReportedByTheProbe() {
        need(SourceCapability.PartialAccess)
        write("a")
        val baseline = identity()
        harness.grantPartialAccessOnly()

        val probe = probe(baseline)

        assertTrue("$probe", probe is SourceProbe.Ok && probe.partialAccess)
    }

    @Test
    fun unmountedVolumeIsNotFound() {
        need(SourceCapability.UnmountVolume)
        write("a")
        val baseline = identity()
        harness.unmountVolume()

        assertVolumeGone(probe(baseline))
        assertEquals(emptySet<String>(), files())
    }

    @Test
    fun removedRootIsNotListedAsAnEmptyFolder() {
        write("a")
        harness.deleteRoot()

        assertEquals(emptySet<String>(), files())
        // A missing volume of the media collection is told by the probe, and the rest is still listed.
        if (reader.kind != SourceKind.MediaStore) assertTrue(unreadableRoot(entries()))
    }

    @Test
    fun otherIdentityIsReportedAsChanged() {
        need(SourceCapability.ChangeIdentity)
        write("a")
        val baseline = identity()
        harness.changeIdentity()

        val probe = probe(baseline)
        val changed = probe is SourceProbe.Changed ||
            (probe is SourceProbe.Ok && probe.changedVolumes.isNotEmpty())

        assertTrue("expected Changed but was $probe", changed)
    }

    @Test
    fun unreadableFolderMakesTheScanIncomplete() {
        need(SourceCapability.FailScan)
        forEveryListingFailure { failure ->
            write("ok")
            write("locked/a")
            harness.failScan(path("locked"), failure)

            val entries = entries()

            assertTrue("$failure", entries.any { it.type == EntryType.UnreadableDirectory })
            assertEquals("$failure", setOf(file("ok")), files())
        }
    }

    // Rule B2.

    @Test
    fun deletedFileWithItsParentListedIsMissing() {
        write("sub/a")
        write("sub/b")
        val cache = baselineCache()
        deleteFile("sub/a")

        assertEquals(MissingCheck.Missing, check("sub/a", cache))
    }

    @Test
    fun aGroupOfTheSameFolderIsAnsweredNameByName() {
        write("sub/a")
        write("sub/b")
        val cache = baselineCache()
        deleteFile("sub/a")
        val gone = harness.fileName("a")
        val there = harness.fileName("b")

        val result = runBlocking { reader.confirmMissing(source, path("sub"), setOf(gone, there), cache) }

        assertEquals(mapOf(gone to MissingCheck.Missing, there to MissingCheck.Present), result)
    }

    @Test
    fun deletedParentFolderIsMissingThroughTheNearestAncestor() {
        write("sub/deeper/a")
        write("other")
        val cache = baselineCache()
        harness.delete(path("sub"))

        assertEquals(MissingCheck.Missing, check("sub/deeper/a", cache))
    }

    @Test
    fun nameNowTakenByAFolderIsUnknown() {
        write("sub/a")
        val cache = baselineCache()
        deleteFile("sub/a")
        harness.write(file("sub/a") + "/" + harness.fileName("inner"), harness.content("inner"), mtime)

        assertEquals(MissingCheck.Unknown, check("sub/a", cache))
    }

    @Test
    fun parentTurnedIntoAFileIsUnknown() {
        write("sub/a")
        write("other")
        val cache = baselineCache()
        harness.delete(path("sub"))
        harness.write(path("sub"), harness.content("sub"), mtime)

        assertEquals(MissingCheck.Unknown, check("sub/a", cache))
    }

    @Test
    fun existingFileIsPresent() {
        write("sub/a")

        assertEquals(MissingCheck.Present, check("sub/a", baselineCache()))
    }

    @Test
    fun fileThatReappearsAfterTheScanIsPresent() {
        write("a")
        val cache = baselineCache()
        deleteFile("a")
        assertEquals(emptySet<String>(), files())
        write("a", "again")

        assertEquals(MissingCheck.Present, check("a", cache))
    }

    @Test
    fun changeOfCaseOnlyIsNotMissing() {
        write("sub/photo")
        val cache = baselineCache()
        deleteFile("sub/photo")
        write("sub/Photo")

        assertNotEquals(MissingCheck.Missing, check("sub/photo", cache))
    }

    @Test
    fun changeOfUnicodeNormalizationOnlyIsNotMissing() {
        val composed = "\u00e9t\u00e9/caf\u00e9"
        val decomposed = Normalizer.normalize(composed, Normalizer.Form.NFD)
        for ((before, after) in listOf(composed to decomposed, decomposed to composed)) {
            createHarness()
            write(before)
            val cache = baselineCache()
            harness.delete(path(before.substringBefore('/')))
            write(after)

            assertNotEquals("$before then $after", MissingCheck.Missing, check(before, cache))
        }
    }

    @Test
    fun withoutBaselineIsUnknown() {
        write("a")
        deleteFile("a")

        assertEquals(MissingCheck.Unknown, check("a", ProbeCache(emptyMap())))
    }

    @Test
    fun otherIdentityThanTheBaselineIsUnknown() {
        need(SourceCapability.ChangeIdentity)
        write("a")
        val cache = baselineCache()
        harness.changeIdentity()

        assertEquals(MissingCheck.Unknown, check("a", cache))
    }

    @Test
    fun aSecondBatchAfterTheIdentityChangedIsUnknown() {
        need(SourceCapability.ChangeIdentity)
        write("a")
        write("b")
        val baseline = identity()
        deleteFile("a")
        assertEquals(MissingCheck.Missing, check("a", ProbeCache(mapOf(source to baseline))))
        harness.changeIdentity()

        assertEquals(MissingCheck.Unknown, check("b", ProbeCache(mapOf(source to baseline))))
    }

    @Test
    fun rootReplacedAfterTheBatchProbeIsUnknown() {
        need(SourceCapability.ChangeIdentity)
        write("a")
        write("b")
        val cache = baselineCache()
        deleteFile("a")
        assertEquals(MissingCheck.Missing, check("a", cache))
        harness.changeIdentity()

        assertEquals(MissingCheck.Unknown, check("b", cache))
    }

    @Test
    fun rootRemovedAfterTheBatchProbeIsUnknown() {
        write("a")
        write("b")
        val cache = baselineCache()
        deleteFile("a")
        assertEquals(MissingCheck.Missing, check("a", cache))
        harness.deleteRoot()

        assertEquals(MissingCheck.Unknown, check("b", cache))
    }

    @Test
    fun removedRootIsUnknown() {
        write("sub/a")
        val cache = baselineCache()
        harness.deleteRoot()

        assertEquals(MissingCheck.Unknown, check("sub/a", cache))
    }

    @Test
    fun unmountedVolumeIsUnknown() {
        need(SourceCapability.UnmountVolume)
        write("a")
        val cache = baselineCache()
        assertEquals(setOf(file("a")), files())
        harness.unmountVolume()

        assertEquals(MissingCheck.Unknown, check("a", cache))
    }

    @Test
    fun volumeUnmountedAfterTheBatchProbeIsUnknown() {
        need(SourceCapability.UnmountVolume)
        write("a")
        write("b")
        val cache = baselineCache()
        deleteFile("a")
        assertEquals(MissingCheck.Missing, check("a", cache))
        harness.unmountVolume()

        assertEquals(MissingCheck.Unknown, check("b", cache))
    }

    @Test
    fun revokedAccessIsUnknown() {
        need(SourceCapability.RevokeAccess)
        write("a")
        val cache = baselineCache()
        deleteFile("a")
        harness.revokeAccess()

        assertEquals(MissingCheck.Unknown, check("a", cache))
    }

    /** A folder source cannot tell an emptied folder from one that its provider failed to read. */
    private val emptyFolderAnswer
        get() = if (reader.kind == SourceKind.Saf) MissingCheck.EmptyFolder else MissingCheck.Missing

    @Test
    fun aFolderLeftEmptyIsFlaggedByAFolderSource() {
        write("sub/a")
        write("other")
        val cache = baselineCache()
        deleteFile("sub/a")

        assertEquals(emptyFolderAnswer, check("sub/a", cache))
    }

    @Test
    fun anAncestorLeftEmptyIsFlaggedByAFolderSource() {
        write("top/sub/a")
        write("other")
        val cache = baselineCache()
        harness.delete(path("top/sub"))

        assertEquals(emptyFolderAnswer, check("top/sub/a", cache))
    }

    @Test
    fun accessRevokedAfterTheBatchProbeIsUnknown() {
        need(SourceCapability.RevokeAccess)
        write("a")
        write("b")
        // A folder left empty is no evidence for some sources (§4.5).
        write("c")
        val cache = baselineCache()
        deleteFile("a")
        deleteFile("b")
        assertEquals(MissingCheck.Missing, check("a", cache))
        harness.revokeAccess()

        assertEquals(MissingCheck.Unknown, check("b", cache))
    }

    @Test
    fun partialAccessIsUnknown() {
        need(SourceCapability.PartialAccess)
        write("a")
        val cache = baselineCache()
        deleteFile("a")
        harness.grantPartialAccessOnly()

        assertEquals(MissingCheck.Unknown, check("a", cache))
    }

    @Test
    fun accessRevokedDuringTheListingIsUnknown() {
        need(SourceCapability.DuringListing)
        need(SourceCapability.RevokeAccess)
        write("sub/a")
        write("sub/b")
        val cache = baselineCache()
        deleteFile("sub/a")
        harness.duringNextListing(path("sub")) { harness.revokeAccess() }

        assertEquals(MissingCheck.Unknown, check("sub/a", cache))
    }

    @Test
    fun volumeUnmountedDuringTheListingIsUnknown() {
        need(SourceCapability.DuringListing)
        need(SourceCapability.UnmountVolume)
        write("sub/a")
        write("sub/b")
        val cache = baselineCache()
        deleteFile("sub/a")
        harness.duringNextListing(path("sub")) { harness.unmountVolume() }

        assertEquals(MissingCheck.Unknown, check("sub/a", cache))
    }

    @Test
    fun partialAccessAfterTheBatchProbeIsUnknown() {
        need(SourceCapability.PartialAccess)
        write("a")
        write("b")
        val cache = baselineCache()
        deleteFile("a")
        deleteFile("b")
        assertEquals(MissingCheck.Missing, check("a", cache))
        harness.grantPartialAccessOnly()

        assertEquals(MissingCheck.Unknown, check("b", cache))
    }

    @Test
    fun withoutDirectFileAccessIsUnknown() {
        need(SourceCapability.DirectFileAccess)
        write("a")
        val cache = baselineCache()
        deleteFile("a")
        harness.loseDirectFileAccess()

        assertEquals(MissingCheck.Unknown, check("a", cache))
    }

    @Test
    fun pendingFileIsNotMissing() {
        need(SourceCapability.PendingEntries)
        write("sub/a")
        val cache = baselineCache()
        harness.makePending(file("sub/a"))

        assertNotEquals(MissingCheck.Missing, check("sub/a", cache))
    }

    @Test
    fun failingProbeIsUnknown() {
        need(SourceCapability.FailProbe)
        write("a")
        val cache = baselineCache()
        deleteFile("a")
        harness.failProbe()

        assertEquals(MissingCheck.Unknown, check("a", cache))
    }

    @Test
    fun failingListingOfTheParentIsUnknown() {
        need(SourceCapability.FailListing)
        forEveryListingFailure { failure ->
            write("sub/a")
            write("sub/b")
            val cache = baselineCache()
            deleteFile("sub/a")
            harness.failListing(path("sub"), failure)

            assertEquals("$failure", MissingCheck.Unknown, check("sub/a", cache))
        }
    }

    @Test
    fun failingListingOfAnAncestorIsUnknown() {
        need(SourceCapability.FailListing)
        forEveryListingFailure { failure ->
            write("top/sub/a")
            write("top/b")
            val cache = baselineCache()
            harness.delete(path("top/sub"))
            harness.failListing(path("top"), failure)

            assertEquals("$failure", MissingCheck.Unknown, check("top/sub/a", cache))
        }
    }

    // A source over several volumes: what happens to one says nothing about another.

    private fun secondFile(stem: String) = harness.secondBase + harness.fileName(stem)

    private fun writeSecond(stem: String) = harness.write(secondFile(stem), harness.content(stem), mtime)

    private fun baselineOfTwoVolumes(): ProbeCache {
        harness.mountSecondVolume()
        write("a")
        writeSecond("c")
        return baselineCache()
    }

    @Test
    fun absentSecondVolumeIsUnknownWhileThePrimaryStillReportsMissing() {
        need(SourceCapability.SecondVolume)
        val cache = baselineOfTwoVolumes()
        deleteFile("a")
        harness.unmountSecondVolume()

        assertEquals(MissingCheck.Missing, check("a", cache))
        assertEquals(MissingCheck.Unknown, checkPath(secondFile("c"), cache))
    }

    @Test
    fun changedSecondVolumeIsUnknownWhileThePrimaryStillReportsMissing() {
        need(SourceCapability.SecondVolume)
        val cache = baselineOfTwoVolumes()
        deleteFile("a")
        harness.changeSecondVolumeIdentity()

        assertEquals(MissingCheck.Missing, check("a", cache))
        assertEquals(MissingCheck.Unknown, checkPath(secondFile("c"), cache))
    }

    @Test
    fun secondVolumeWithoutBaselineIsUnknown() {
        need(SourceCapability.SecondVolume)
        write("a")
        val cache = baselineCache()
        harness.mountSecondVolume()
        writeSecond("c")
        harness.delete(secondFile("c"))
        deleteFile("a")

        assertEquals(MissingCheck.Missing, check("a", cache))
        assertEquals(MissingCheck.Unknown, checkPath(secondFile("c"), cache))
    }

    @Test
    fun documentSourceNeverReportsMissing() {
        need(SourceCapability.DocumentSource)
        val name = harness.fileName("one")
        val document = harness.documentSource(name, harness.content("one"))
        val cache = baselineCache(document)
        assertEquals(listOf(name), entries(document).map { it.relativePath })
        harness.deleteDocument()

        assertEquals(MissingCheck.Unknown, checkPath(name, cache, document))
    }

    @Test
    fun fileOnDiskButNotInTheIndexIsNotMissing() {
        need(SourceCapability.HideFromIndex)
        write("a")
        val cache = baselineCache()
        harness.hideFromIndex(file("a"))

        assertNotEquals(MissingCheck.Missing, check("a", cache))
    }
}
