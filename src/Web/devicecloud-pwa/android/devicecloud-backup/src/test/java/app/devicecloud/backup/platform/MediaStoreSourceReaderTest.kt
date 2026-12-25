package app.devicecloud.backup.platform

import app.devicecloud.engine.platform.EntryType
import app.devicecloud.engine.platform.MissingCheck
import app.devicecloud.engine.platform.ProbeCache
import app.devicecloud.engine.platform.RootIdentity
import app.devicecloud.engine.platform.SourceEntry
import app.devicecloud.engine.platform.SourceProbe
import app.devicecloud.engine.platform.SourceRef
import java.io.IOException
import java.time.Instant
import kotlinx.coroutines.flow.take
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

private const val PRIMARY = "external_primary"
private const val CARD = "1a2b-3c4d"

/** What the contract suite does not cover: paths, dates and incomplete enumerations of MediaStore. */
class MediaStoreSourceReaderTest {
    private val platform = FakeMediaPlatform().apply { files.mount(PRIMARY) }
    private val files = platform.files
    private val reader = MediaStoreSourceReader(platform)
    private val source = SourceRef(MediaStoreSourceReader.CLIENT_PATH)
    private val mtime = Instant.parse("2026-03-04T05:06:07Z")

    private fun write(path: String, volume: String = PRIMARY) = files.write(volume, path, path.toByteArray(), mtime)

    private fun entries() = runBlocking { reader.enumerate(source).toList() }

    private fun paths(found: List<SourceEntry> = entries()) =
        found.filter { it.type == EntryType.File }.map { it.relativePath }.toSet()

    private fun incomplete(found: List<SourceEntry>) =
        found.any { it.type == EntryType.UnreadableDirectory && it.relativePath == "" }

    private fun probe(baseline: RootIdentity? = null) = runBlocking { reader.probe(source, baseline) }

    private fun ok(baseline: RootIdentity? = null): SourceProbe.Ok {
        val probe = probe(baseline)
        assertTrue("expected Ok but was $probe", probe is SourceProbe.Ok)
        return probe as SourceProbe.Ok
    }

    private fun identity() = ok().identity

    @Test
    fun onlyTheMediaCollectionIsAccepted() {
        assertEquals(
            listOf(true, false, false),
            listOf("content://media/external/file", "content://media/external/images/media", "/sdcard/DCIM")
                .map(reader::accepts),
        )
    }

    @Test
    fun pathsCarryThePrefixOfTheirVolume() {
        files.mount(CARD)
        write("DCIM/Camera/1.jpg")
        write("DCIM/Camera/1.jpg", CARD)
        write("root.jpg")
        write("Music/song.mp3")
        write("Documents/report.pdf")

        assertEquals(
            setOf("interno/DCIM/Camera/1.jpg", "sd-$CARD/DCIM/Camera/1.jpg", "interno/root.jpg"),
            paths(),
        )
        assertEquals(
            setOf(PRIMARY, CARD),
            entries().map { it.volume }.toSet(),
        )
    }

    @Test
    fun pendingItemsAreNotListed() {
        write("DCIM/a.jpg")
        platform.pending += PRIMARY to "DCIM/half.jpg"

        val found = entries()

        assertEquals(setOf("interno/DCIM/a.jpg"), paths(found))
        assertFalse(incomplete(found))
    }

    @Test
    fun aVolumeThatWasRemovedIsAbsentAndTheRestIsListed() {
        files.mount(CARD)
        write("DCIM/a.jpg")
        write("DCIM/b.jpg", CARD)
        val baseline = identity()
        files.unmount(CARD)

        assertEquals(setOf(CARD), ok(baseline).absentVolumes)
        assertEquals(setOf("interno/DCIM/a.jpg"), paths())
    }

    @Test
    fun aNewGlobalVersionOfApi29ChangesEveryVolume() {
        files.mount(CARD)
        platform.globalVersion = "V1"
        val baseline = identity()
        platform.globalVersion = "V2"

        val probe = probe(baseline)

        assertTrue("$probe", probe is SourceProbe.Changed)
        assertEquals(setOf(PRIMARY, CARD), baseline.volumes.filterValues { it == "V1" }.keys)
    }

    @Test
    fun partialAccessListsTheVisibleItemsOnly() {
        write("DCIM/a.jpg")
        write("DCIM/b.jpg")
        platform.access = MediaAccess.Partial

        val probe = probe()

        assertTrue("$probe", probe is SourceProbe.Ok && probe.partialAccess)
        assertEquals(2, paths().size)
    }

    @Test
    fun aListingCutShortIsIncomplete() {
        write("DCIM/a.jpg")
        write("DCIM/b.jpg")
        platform.truncatedRows = 1

        val found = entries()

        assertTrue("$found", incomplete(found))
    }

    @Test
    fun aMissingCursorIsIncomplete() {
        write("DCIM/a.jpg")
        platform.noCursor = true

        val found = entries()

        assertTrue("$found", incomplete(found))
        assertEquals(emptySet<String>(), paths(found))
    }

    @Test
    fun aFailureHalfWayIsIncompleteAndClosesTheCursor() {
        write("DCIM/a.jpg")
        write("DCIM/b.jpg")
        platform.afterRows = 1 to { throw IllegalStateException("provider died") }

        val found = entries()

        assertTrue("$found", incomplete(found))
        assertEquals(0, platform.openCursors)
    }

    @Test
    fun aVolumeRemovedDuringTheListingIsIncomplete() {
        files.mount(CARD)
        write("DCIM/a.jpg", CARD)
        write("DCIM/b.jpg", CARD)
        platform.afterRows = 1 to { files.unmount(CARD) }

        val found = entries()

        assertTrue("$found", incomplete(found))
    }

    @Test
    fun aMediaStoreRebuiltDuringTheListingIsIncomplete() {
        write("DCIM/a.jpg")
        write("DCIM/b.jpg")
        platform.afterRows = 1 to { files.rebuildMediaStore(PRIMARY) }

        val found = entries()

        assertTrue("$found", incomplete(found))
    }

    @Test
    fun accessThatBecomesPartialDuringTheListingIsIncomplete() {
        write("DCIM/a.jpg")
        write("DCIM/b.jpg")
        platform.afterRows = 1 to { platform.access = MediaAccess.Partial }

        val found = entries()

        assertTrue("$found", incomplete(found))
    }

    @Test
    fun entriesAreStreamedAndTheCursorClosedWhenTheCollectorStops() {
        repeat(1000) { write("DCIM/$it.jpg") }

        val first = runBlocking { reader.enumerate(source).take(1).toList() }

        assertEquals(1, first.size)
        assertEquals(1, platform.queriedRows)
        assertEquals(0, platform.openCursors)
    }

    @Test
    fun anItemInTheIndexButNotOnDiskIsNotMissing() {
        write("DCIM/a.jpg")
        write("DCIM/b.jpg")
        val cache = ProbeCache(mapOf(source to identity()))
        files.delete(PRIMARY, "DCIM/a.jpg")
        platform.pending += PRIMARY to "DCIM/a.jpg"

        val result = runBlocking { reader.confirmMissing(source, "interno/DCIM", setOf("a.jpg"), cache) }

        assertEquals(mapOf("a.jpg" to MissingCheck.Unknown), result)
    }

    @Test
    fun anItemMovedToTheTrashIsMissing() {
        write("DCIM/a.jpg")
        val cache = ProbeCache(mapOf(source to identity()))
        files.delete(PRIMARY, "DCIM/a.jpg")
        files.write(PRIMARY, "DCIM/.trashed-1700000000-a.jpg", byteArrayOf(1), mtime)
        files.hideFromIndex(PRIMARY, "DCIM/.trashed-1700000000-a.jpg")

        val result = runBlocking { reader.confirmMissing(source, "interno/DCIM", setOf("a.jpg"), cache) }

        assertEquals(mapOf("a.jpg" to MissingCheck.Missing), result)
    }

    @Test
    fun withoutTheOriginalsTheWholeSourceIsNotReadable() {
        write("DCIM/a.jpg")
        platform.originals = false

        assertEquals(SourceProbe.AccessLost, probe())
    }

    @Test
    fun theSameBaselineIsStillGoodOnceTheOriginalsAreReadable() {
        write("DCIM/a.jpg")
        val baseline = identity()
        platform.originals = false
        probe(baseline)
        platform.originals = true

        val again = ok(baseline)

        assertEquals(baseline to emptySet<String>(), again.identity to again.changedVolumes)
    }

    @Test
    fun withoutTheOriginalsNothingIsListed() {
        write("DCIM/a.jpg")
        platform.originals = false

        val found = entries()

        assertEquals(emptySet<String>() to true, paths(found) to incomplete(found))
    }

    @Test
    fun aListingDuringWhichTheOriginalsAreLostIsIncomplete() {
        write("DCIM/a.jpg")
        write("DCIM/b.jpg")
        platform.afterRows = 1 to { platform.originals = false }

        assertTrue(incomplete(entries()))
    }

    @Test
    fun nothingIsMissingOnceTheOriginalsAreLost() {
        write("DCIM/a.jpg")
        write("DCIM/b.jpg")
        val cache = ProbeCache(mapOf(source to identity()))
        confirm("interno/DCIM", "b.jpg", cache = cache)
        files.delete(PRIMARY, "DCIM/a.jpg")
        platform.originals = false

        assertEquals(mapOf("a.jpg" to MissingCheck.Unknown), confirm("interno/DCIM", "a.jpg", cache = cache))
    }

    private fun confirm(folder: String, vararg names: String, cache: ProbeCache) =
        runBlocking { reader.confirmMissing(source, folder, names.toSet(), cache) }

    @Test
    fun aFileThatTheIndexHidesIsStillPresent() {
        write("DCIM/a.jpg")
        write("DCIM/b.jpg")
        val cache = ProbeCache(mapOf(source to identity()))
        files.hideFromIndex(PRIMARY, "DCIM/a.jpg")
        files.delete(PRIMARY, "DCIM/b.jpg")

        assertEquals(
            mapOf("a.jpg" to MissingCheck.Present, "b.jpg" to MissingCheck.Missing),
            confirm("interno/DCIM", "a.jpg", "b.jpg", cache = cache),
        )
    }

    @Test
    fun aFileWhoseStatusCannotBeReadIsNotMissing() {
        write("DCIM/a.jpg")
        val cache = ProbeCache(mapOf(source to identity()))
        files.delete(PRIMARY, "DCIM/a.jpg")
        platform.unreadableStatus += PRIMARY to "DCIM/a.jpg"

        assertEquals(mapOf("a.jpg" to MissingCheck.Unknown), confirm("interno/DCIM", "a.jpg", cache = cache))
    }

    @Test
    fun aBaselineOfOnlyTheAbsentCardLeavesTheOtherVolumesUsable() {
        files.mount(CARD)
        val baseline = RootIdentity(volumes = mapOf(CARD to identity().volumes.getValue(CARD)))
        files.unmount(CARD)

        assertEquals(setOf(CARD), ok(baseline).absentVolumes)
    }

    @Test
    fun withoutAnyMountedVolumeTheSourceIsNotFound() {
        val baseline = identity()
        files.unmount(PRIMARY)

        assertEquals(SourceProbe.NotFound, probe(baseline))
    }

    @Test
    fun theDateAddedStandsInForAMissingModificationDate() {
        val rows = listOf(MediaRow(1, "DCIM", "a.jpg", 1, null, 100, false), MediaRow(2, "DCIM", "b.jpg", 1, 0, null, false))
        val reader = MediaStoreSourceReader(object : MediaPlatform by platform {
            override fun media(volume: String): MediaRows = object : MediaRows {
                private val next = rows.iterator()
                override val count = rows.size

                override fun next() = if (next.hasNext()) next.next() else null

                override fun close() = Unit
            }
        })

        val dates = runBlocking { reader.enumerate(source).toList() }.map { it.mtimeUtc }

        assertEquals(listOf(Instant.ofEpochSecond(100), null), dates)
    }

    @Test
    fun openReadOfAPendingItemFails() {
        platform.pending += PRIMARY to "DCIM/half.jpg"
        files.mkdirs(PRIMARY, "DCIM")

        val failure = runCatching { runBlocking { reader.openRead(source, "interno/DCIM/half.jpg") } }

        assertTrue("${failure.exceptionOrNull()}", failure.exceptionOrNull() is IOException)
    }

    @Test
    fun openReadUsesTheItemOfItsVolume() {
        files.mount(CARD)
        write("DCIM/a.jpg")
        files.write(CARD, "DCIM/a.jpg", "from the card".toByteArray(), mtime)

        val content = runBlocking { reader.openRead(source, "sd-$CARD/DCIM/a.jpg") }.use { it.stream.readBytes() }

        assertEquals("from the card", String(content))
    }

    private fun content(path: String, of: MediaStoreSourceReader = reader) =
        String(runBlocking { of.openRead(source, path) }.use { it.stream.readBytes() })

    @Test
    fun theFilesOfAScanAreNotSearchedByNameToBeOpened() {
        val names = listOf("DCIM/a.jpg", "DCIM/b.jpg", "root.jpg")
        names.forEach { write(it) }
        val found = paths()

        // The scan opens every file twice.
        val read = found.flatMap { listOf(content(it), content(it)) }

        assertEquals(names.flatMap { listOf(it, it) }.sorted(), read.sorted())
        assertEquals(0 to 6, platform.nameSearches to platform.idLookups)
    }

    @Test
    fun aFileFoundByNameIsNotSearchedAgain() {
        write("DCIM/a.jpg")

        repeat(3) { content("interno/DCIM/a.jpg") }

        assertEquals(1, platform.nameSearches)
    }

    @Test
    fun aRememberedRowThatIsNowAnotherPathIsNotTheFile() {
        write("DCIM/a.jpg")
        val moved = object : MediaPlatform by platform {
            override fun row(volume: String, id: Long): MediaRows = object : MediaRows {
                private val next = listOf(MediaRow(id, "DCIM", "renamed.jpg", 1, 1, 1, false)).iterator()
                override val count = 1

                override fun next() = if (next.hasNext()) next.next() else null

                override fun close() = Unit
            }
        }
        val reader = MediaStoreSourceReader(moved)
        runBlocking { reader.enumerate(source).toList() }

        assertEquals("DCIM/a.jpg", content("interno/DCIM/a.jpg", reader))
        assertEquals(1, platform.nameSearches)
    }

    @Test
    fun onlySoManyItemsOfAScanAreRemembered() {
        val bounded = MediaStoreSourceReader(platform, rememberedItems = 2)
        listOf("a.jpg", "b.jpg", "c.jpg").forEach { write(it) }
        runBlocking { bounded.enumerate(source).toList() }

        // Newest first: opening the forgotten one would push another out.
        listOf("interno/c.jpg", "interno/b.jpg", "interno/a.jpg").forEach { content(it, bounded) }

        assertEquals(1, platform.nameSearches)
    }

    @Test
    fun theVolumeOfAPathIsTheOneTheScanGivesItsEntries() {
        files.mount(CARD)
        write("DCIM/a.jpg")
        write("DCIM/b.jpg", CARD)

        val found = entries().filter { it.type == EntryType.File }

        assertEquals(listOf(PRIMARY, CARD), found.map { reader.volumeOf(it.relativePath) })
        assertEquals(found.map { it.volume }, found.map { reader.volumeOf(it.relativePath) })
    }
}
