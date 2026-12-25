package app.devicecloud.backup.platform

import app.devicecloud.engine.platform.contract.ListingFailure
import app.devicecloud.engine.platform.EntryType
import app.devicecloud.engine.platform.MissingCheck
import app.devicecloud.engine.platform.ProbeCache
import app.devicecloud.engine.platform.RootIdentity
import app.devicecloud.engine.platform.SourceEntry
import app.devicecloud.engine.platform.SourceProbe
import app.devicecloud.engine.platform.SourceRef
import java.io.File
import java.io.IOException
import java.nio.file.Files
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

@RunWith(RobolectricTestRunner::class)
class PathSourceReaderTest {
    private val world = PathWorld()
    private val access = world.access
    private val reader = PathSourceReader(access)
    private val source = world.source

    private fun entries(ref: SourceRef = source): List<SourceEntry> = runBlocking { reader.enumerate(ref).toList() }

    private fun paths(ref: SourceRef = source, type: EntryType = EntryType.File) =
        entries(ref).filter { it.type == type }.map { it.relativePath }.toSet()

    private fun probe(ref: SourceRef = source, baseline: RootIdentity? = null) =
        runBlocking { reader.probe(ref, baseline) }

    private fun identity(ref: SourceRef = source) = (probe(ref) as SourceProbe.Ok).identity

    private fun missing(ref: SourceRef, folder: String, name: String, cache: ProbeCache) =
        runBlocking { reader.confirmMissing(ref, folder, setOf(name), cache) }.getValue(name)

    private fun cache(ref: SourceRef = source) = ProbeCache(mapOf(ref to identity(ref)))

    private fun assertNotReadable(path: String, ref: SourceRef = source) {
        val failure = runCatching { runBlocking { reader.openRead(ref, path).close() } }.exceptionOrNull()
        assertTrue("$path: expected IOException but was $failure", failure is IOException)
    }

    private fun link(path: String, target: File) =
        Files.createSymbolicLink(world.file(path).toPath(), target.toPath())

    private fun outside() = File(world.volumeRoot, "outside").also { world.write(File(it, "secret.txt"), byteArrayOf(1)) }

    @Test
    fun acceptsAbsolutePathsOnly() {
        assertTrue(reader.accepts("/storage/emulated/0/Documents"))
        assertTrue(!reader.accepts("Documents"))
        assertTrue(!reader.accepts("content://media/external/file"))
    }

    @Test
    fun aRefusedFolderIsNeitherListedNorExamined() {
        world.write("Android/data/x/a.bin")
        world.write("Android/obb/b.bin")
        world.write("Android/media/c.jpg")
        var listedRefused = false
        access.failListings[world.file("Android/data").path] = ListingFailure.NullFileList
        access.afterNextListing(world.file("Android/data").path) { listedRefused = true }
        access.failStat = setOf(world.file("Android/obb").path)
        val refused = setOf("Android/data", "Android/obb")

        val found = runBlocking { reader.enumerate(source) { it !in refused }.toList() }

        // Nothing is unreadable, so the scan of the whole storage is complete.
        assertEquals("$found", listOf("Android/media/c.jpg"), found.map { it.relativePath })
        assertEquals(EntryType.File, found.single().type)
        assertTrue("a refused folder was listed", !listedRefused)
    }

    @Test
    fun linksAreListedAndNeverFollowed() {
        world.write("a.txt")
        link("dir", outside())
        link("file", File(outside(), "secret.txt"))

        assertEquals(setOf("a.txt"), paths())
        assertEquals(setOf("dir", "file"), paths(type = EntryType.Symlink))
        assertNotReadable("file")
        assertNotReadable("dir/secret.txt")
        assertNotReadable("../outside/secret.txt")
    }

    @Test
    fun aFolderTurnedIntoALinkWhileItIsListedIsNotTheTree() {
        world.write("sub/a.txt")
        val outside = outside()
        access.afterNextListing(world.file("sub").path) {
            check(world.file("sub").deleteRecursively())
            link("sub", outside)
        }

        val found = entries()

        assertTrue("$found", found.any { it.type == EntryType.UnreadableDirectory && it.relativePath == "sub" })
        assertTrue("$found", found.none { it.type == EntryType.File })
    }

    @Test
    fun aCardEjectedWhileListingIsNeverAnEmptyFolder() {
        world.write("a.txt")
        access.afterNextListing(world.root.path) { access.mounted = false }

        assertEquals(listOf(""), entries().filter { it.type == EntryType.UnreadableDirectory }.map { it.relativePath })
    }

    @Test
    fun anEntryThatCannotBeExaminedMakesItsSubtreeIncomplete() {
        world.write("sub/a.txt")
        world.write("b.txt")
        access.failStat = setOf(world.file("sub").path)

        assertEquals(setOf("sub"), paths(type = EntryType.UnreadableDirectory))
        assertEquals(setOf("b.txt"), paths())
    }

    @Test
    fun specialFilesAreIgnored() {
        world.write("a.txt")
        check(ProcessBuilder("mkfifo", world.file("pipe").path).start().waitFor() == 0)

        assertEquals(listOf("a.txt"), entries().map { it.relativePath })
        assertNotReadable("pipe")
    }

    @Test
    fun aNameThatCannotBeDecodedIsReportedWithoutTheName() {
        world.write("sub/real�.txt")
        access.extraNames[world.file("sub").path] = listOf("bad�.txt")

        val found = entries()

        assertEquals(listOf("sub"), found.filter { it.type == EntryType.UndecodableName }.map { it.relativePath })
        assertEquals(listOf("sub/real�.txt"), found.filter { it.type == EntryType.File }.map { it.relativePath })
    }

    @Test
    fun theAppFoldersAreNeverEnumeratedNorRead() {
        val whole = SourceRef(world.volumeRoot.path)
        val hidden = listOf("Android/data/app.devicecloud.android/x", "Android/Media/App.DeviceCloud.Android/y")
        hidden.forEach { world.write(File(world.volumeRoot, it), byteArrayOf(1)) }
        world.write(File(world.volumeRoot, "Android/media/other.app/z"), byteArrayOf(1))

        assertEquals(setOf("Android/media/other.app/z"), paths(whole))
        hidden.forEach { assertNotReadable(it, whole) }
    }

    @Test
    fun theRootIsCanonicalizedInEveryProbe() {
        val alias = SourceRef("/sdcard/Documents")
        access.aliases = mapOf("/sdcard" to world.volumeRoot.path)
        world.write("a.txt")

        assertEquals(identity(source), identity(alias))
        assertEquals(setOf("a.txt"), paths(alias))
    }

    @Test
    fun theIdentityIsTheVolumeAndTheInodeOfTheRoot() {
        val inode = Files.getAttribute(world.root.toPath(), "unix:ino")
        val baseline = identity()

        assertTrue("$baseline", baseline.root!!.startsWith("primary|") && baseline.root!!.endsWith("|$inode"))
        world.recreateRoot()
        assertTrue(probe(baseline = baseline) is SourceProbe.Changed)
    }

    @Test
    fun withoutTheInodeARecreatedFolderKeepsItsIdentityButAFileInItsPlaceDoesNot() {
        val volumeOnly = PathSourceReader(access, useRootInodeIdentity = false)
        fun probe(baseline: RootIdentity?) = runBlocking { volumeOnly.probe(source, baseline) }
        val baseline = (probe(null) as SourceProbe.Ok).identity

        world.recreateRoot()
        assertTrue(probe(baseline) is SourceProbe.Ok)

        check(world.root.delete())
        world.write(world.root, byteArrayOf(1))
        assertTrue(probe(baseline) is SourceProbe.Changed)
    }

    @Test
    fun aSingleFileIsItsOwnRoot() {
        world.write("report.pdf", "pdf".toByteArray())
        val file = SourceRef(world.file("report.pdf").path)

        assertTrue(probe(file) is SourceProbe.Ok)
        assertEquals(listOf("report.pdf"), entries(file).map { it.relativePath })
        runBlocking { reader.openRead(file, "report.pdf") }.use { assertEquals("pdf", it.stream.readBytes().decodeToString()) }
        assertNotReadable("other.pdf", file)
        assertEquals(MissingCheck.Present, missing(file, "", "report.pdf", cache(file)))
    }

    @Test
    fun aSingleFileOfAnEjectedCardIsUnknown() {
        world.write("a.jpg")
        val file = SourceRef(world.file("a.jpg").path)
        val cache = cache(file)
        access.mounted = false

        assertEquals(SourceProbe.NotFound, probe(file))
        assertEquals(MissingCheck.Unknown, missing(file, "", "a.jpg", cache))
    }

    @Test
    fun aPathOfAnotherUserProfileOrOutsideTheVolumesIsNotFound() {
        val anyVolume = object : PathAccess(androidx.test.core.app.ApplicationProvider.getApplicationContext()) {
            override fun userId() = 0
            override fun canRead() = true
            override fun volume(path: String) = "primary"
            override fun canonical(path: String) = path
            override fun stat(path: String) = PathStat(PathKind.Folder, 1, 2, 0, null)
        }
        fun probeOf(path: String) = runBlocking { PathSourceReader(anyVolume).probe(SourceRef(path), null) }

        assertEquals(SourceProbe.NotFound, probeOf("/storage/emulated/10/Documents"))
        assertEquals(SourceProbe.NotFound, probeOf("/storage/emulated"))
        assertTrue(probeOf("/storage/emulated/0/Documents") is SourceProbe.Ok)
        assertEquals(SourceProbe.NotFound, probe(SourceRef("/proc")))
    }

    @Test
    fun aRootThatCannotBeExaminedThrows() {
        access.failStat = setOf(world.root.path)

        assertTrue(runCatching { probe() }.exceptionOrNull() is IOException)
        assertNotEquals(emptyList<SourceEntry>(), entries())
    }

    @Test
    fun accessNeedsAllFilesOrLegacyStorageWithItsPermission() {
        assertTrue(PathAccess.grantsAccess(30, allFiles = true, legacy = false, readPermission = false))
        assertTrue(!PathAccess.grantsAccess(36, allFiles = false, legacy = true, readPermission = true))
        assertTrue(PathAccess.grantsAccess(29, allFiles = false, legacy = true, readPermission = true))
        assertTrue(!PathAccess.grantsAccess(29, allFiles = false, legacy = false, readPermission = true))
        assertTrue(!PathAccess.grantsAccess(29, allFiles = false, legacy = true, readPermission = false))
    }
}
