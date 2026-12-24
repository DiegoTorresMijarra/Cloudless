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

    /** Listing the folder [path] (without trailing `/`) fails from now on. */
    open fun failListing(path: String): Unit = notDeclared()

    /** Examining the root fails from now on. */
    open fun failProbe(): Unit = notDeclared()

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

    private fun write(name: String, text: String = name) = harness.write(path(name), text.toByteArray(), mtime)

    private fun entries(ref: SourceRef = source): List<SourceEntry> = runBlocking { reader.enumerate(ref).toList() }

    private fun files() = entries().filter { it.type == EntryType.File }.map { it.relativePath }.toSet()

    private fun probe(baseline: RootIdentity? = null, ref: SourceRef = source) =
        runBlocking { reader.probe(ref, baseline) }

    private fun identity(ref: SourceRef = source): RootIdentity {
        val probe = probe(ref = ref)
        assertTrue("expected Ok but was $probe", probe is SourceProbe.Ok)
        return (probe as SourceProbe.Ok).identity
    }

    private fun baselineCache(ref: SourceRef = source) = ProbeCache(mapOf(ref to identity(ref)))

    private fun check(name: String, cache: ProbeCache, ref: SourceRef = source) =
        runBlocking { reader.confirmMissing(ref, path(name), cache) }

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
    fun acceptsItsClientPathOnly() {
        assertTrue(reader.accepts(source.clientPath))
        assertFalse(reader.accepts(harness.foreignClientPath))
    }

    @Test
    fun probeOfAnAccessibleSourceIsOkAndItsIdentityStable() {
        write("a.txt")
        val first = identity()

        assertEquals(first, identity())
        assertTrue(probe(first) is SourceProbe.Ok)
    }

    @Test
    fun enumerateListsNestedFilesWithSizeAndMtime() {
        write("a.txt", "abc")
        write("sub/deeper/b.txt", "hello")

        val found = entries().filter { it.type == EntryType.File }.associateBy { it.relativePath }

        assertEquals(setOf(path("a.txt"), path("sub/deeper/b.txt")), found.keys)
        assertEquals(3L, found.getValue(path("a.txt")).size)
        assertEquals(5L, found.getValue(path("sub/deeper/b.txt")).size)
        assertEquals(mtime, found.getValue(path("a.txt")).mtimeUtc)
    }

    @Test
    fun enumerateMarksHiddenEntries() {
        write("visible.txt")
        write(".hidden.txt")
        write(".cache/inside.txt")

        val hidden = entries().associate { it.relativePath to it.hidden }

        assertEquals(false, hidden[path("visible.txt")])
        assertEquals(true, hidden[path(".hidden.txt")])
        assertEquals(true, hidden[path(".cache/inside.txt")])
    }

    @Test
    fun enumerateDoesNotReadContent() {
        need(SourceCapability.FailContent)
        write("broken.bin", "12345")
        harness.failContent(path("broken.bin"))

        val entry = entries().single { it.relativePath == path("broken.bin") }

        assertEquals(5L, entry.size)
        assertEquals(mtime, entry.mtimeUtc)
    }

    @Test
    fun openReadGivesContentSizeAndMtime() {
        write("a.txt", "content")

        runBlocking { reader.openRead(source, path("a.txt")) }.use {
            assertEquals(7L, it.size)
            assertEquals(mtime, it.mtimeUtc)
            assertArrayEquals("content".toByteArray(), it.stream.readBytes())
        }
    }

    @Test
    fun openReadOfAnAbsentFileThrowsIOException() {
        val failure = runCatching { runBlocking { reader.openRead(source, path("nope.txt")) } }.exceptionOrNull()

        assertTrue("expected IOException but was $failure", failure is IOException)
    }

    @Test
    fun revokedAccessIsAccessLostWithoutEntries() {
        need(SourceCapability.RevokeAccess)
        write("a.txt")
        val baseline = identity()
        harness.revokeAccess()

        assertEquals(SourceProbe.AccessLost, probe(baseline))
        assertEquals(emptyList<SourceEntry>(), entries())
    }

    @Test
    fun unmountedVolumeIsNotFound() {
        need(SourceCapability.UnmountVolume)
        write("a.txt")
        val baseline = identity()
        harness.unmountVolume()

        assertVolumeGone(probe(baseline))
        assertEquals(emptySet<String>(), files())
    }

    @Test
    fun removedRootIsNotListed() {
        write("a.txt")
        harness.deleteRoot()

        assertEquals(emptySet<String>(), files())
    }

    @Test
    fun otherIdentityIsReportedAsChanged() {
        need(SourceCapability.ChangeIdentity)
        write("a.txt")
        val baseline = identity()
        harness.changeIdentity()

        val probe = probe(baseline)
        val changed = probe is SourceProbe.Changed ||
            (probe is SourceProbe.Ok && probe.changedVolumes.isNotEmpty())

        assertTrue("expected Changed but was $probe", changed)
    }

    @Test
    fun unreadableFolderMakesTheScanIncomplete() {
        need(SourceCapability.FailListing)
        write("ok.txt")
        write("locked/a.txt")
        harness.failListing(path("locked"))

        val entries = entries()

        assertTrue(entries.any { it.type == EntryType.UnreadableDirectory })
        assertEquals(setOf(path("ok.txt")), files())
    }

    // Rule B2.

    @Test
    fun deletedFileWithItsParentListedIsMissing() {
        write("sub/a.txt")
        write("sub/b.txt")
        val cache = baselineCache()
        harness.delete(path("sub/a.txt"))

        assertEquals(MissingCheck.Missing, check("sub/a.txt", cache))
    }

    @Test
    fun deletedParentFolderIsMissingThroughTheNearestAncestor() {
        write("sub/deeper/a.txt")
        write("other.txt")
        val cache = baselineCache()
        harness.delete(path("sub"))

        assertEquals(MissingCheck.Missing, check("sub/deeper/a.txt", cache))
    }

    @Test
    fun existingFileIsPresent() {
        write("sub/a.txt")

        assertEquals(MissingCheck.Present, check("sub/a.txt", baselineCache()))
    }

    @Test
    fun fileThatReappearsAfterTheScanIsPresent() {
        write("a.txt")
        val cache = baselineCache()
        harness.delete(path("a.txt"))
        assertEquals(emptySet<String>(), files())
        write("a.txt", "again")

        assertEquals(MissingCheck.Present, check("a.txt", cache))
    }

    @Test
    fun changeOfCaseOnlyIsNotMissing() {
        write("sub/photo.jpg")
        val cache = baselineCache()
        harness.delete(path("sub/photo.jpg"))
        write("sub/Photo.JPG")

        assertNotEquals(MissingCheck.Missing, check("sub/photo.jpg", cache))
    }

    @Test
    fun withoutBaselineIsUnknown() {
        write("a.txt")
        harness.delete(path("a.txt"))

        assertEquals(MissingCheck.Unknown, check("a.txt", ProbeCache(emptyMap())))
    }

    @Test
    fun otherIdentityThanTheBaselineIsUnknown() {
        need(SourceCapability.ChangeIdentity)
        write("a.txt")
        val cache = baselineCache()
        harness.changeIdentity()

        assertEquals(MissingCheck.Unknown, check("a.txt", cache))
    }

    @Test
    fun removedRootIsUnknown() {
        write("sub/a.txt")
        val cache = baselineCache()
        harness.deleteRoot()

        assertEquals(MissingCheck.Unknown, check("sub/a.txt", cache))
    }

    @Test
    fun unmountedVolumeIsUnknown() {
        need(SourceCapability.UnmountVolume)
        write("a.txt")
        val cache = baselineCache()
        assertEquals(setOf(path("a.txt")), files())
        harness.unmountVolume()

        assertEquals(MissingCheck.Unknown, check("a.txt", cache))
    }

    @Test
    fun volumeUnmountedAfterTheBatchProbeIsUnknown() {
        need(SourceCapability.UnmountVolume)
        write("a.txt")
        write("b.txt")
        val cache = baselineCache()
        harness.delete(path("a.txt"))
        assertEquals(MissingCheck.Missing, check("a.txt", cache))
        harness.unmountVolume()

        assertEquals(MissingCheck.Unknown, check("b.txt", cache))
    }

    @Test
    fun revokedAccessIsUnknown() {
        need(SourceCapability.RevokeAccess)
        write("a.txt")
        val cache = baselineCache()
        harness.delete(path("a.txt"))
        harness.revokeAccess()

        assertEquals(MissingCheck.Unknown, check("a.txt", cache))
    }

    @Test
    fun accessRevokedAfterTheBatchProbeIsUnknown() {
        need(SourceCapability.RevokeAccess)
        write("a.txt")
        write("b.txt")
        val cache = baselineCache()
        harness.delete(path("a.txt"))
        harness.delete(path("b.txt"))
        assertEquals(MissingCheck.Missing, check("a.txt", cache))
        harness.revokeAccess()

        assertEquals(MissingCheck.Unknown, check("b.txt", cache))
    }

    @Test
    fun partialAccessIsUnknown() {
        need(SourceCapability.PartialAccess)
        write("a.txt")
        val cache = baselineCache()
        harness.delete(path("a.txt"))
        harness.grantPartialAccessOnly()

        assertEquals(MissingCheck.Unknown, check("a.txt", cache))
    }

    @Test
    fun failingProbeIsUnknown() {
        need(SourceCapability.FailProbe)
        write("a.txt")
        val cache = baselineCache()
        harness.delete(path("a.txt"))
        harness.failProbe()

        assertEquals(MissingCheck.Unknown, check("a.txt", cache))
    }

    @Test
    fun failingListingOfTheParentIsUnknown() {
        need(SourceCapability.FailListing)
        write("sub/a.txt")
        write("sub/b.txt")
        val cache = baselineCache()
        harness.delete(path("sub/a.txt"))
        harness.failListing(path("sub"))

        assertEquals(MissingCheck.Unknown, check("sub/a.txt", cache))
    }

    @Test
    fun failingListingOfAnAncestorIsUnknown() {
        need(SourceCapability.FailListing)
        write("top/sub/a.txt")
        write("top/b.txt")
        val cache = baselineCache()
        harness.delete(path("top/sub"))
        harness.failListing(path("top"))

        assertEquals(MissingCheck.Unknown, check("top/sub/a.txt", cache))
    }

    @Test
    fun documentSourceNeverReportsMissing() {
        need(SourceCapability.DocumentSource)
        val document = harness.documentSource("one.pdf", "pdf".toByteArray())
        val cache = baselineCache(document)
        assertEquals(listOf("one.pdf"), entries(document).map { it.relativePath })

        assertNotEquals(MissingCheck.Missing, runBlocking { reader.confirmMissing(document, "other.pdf", cache) })
    }

    @Test
    fun fileOnDiskButNotInTheIndexIsNotMissing() {
        need(SourceCapability.HideFromIndex)
        write("a.txt")
        val cache = baselineCache()
        harness.hideFromIndex(path("a.txt"))

        assertNotEquals(MissingCheck.Missing, check("a.txt", cache))
    }
}
