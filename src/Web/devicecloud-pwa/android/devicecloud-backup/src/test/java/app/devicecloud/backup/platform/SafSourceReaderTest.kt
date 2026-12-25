package app.devicecloud.backup.platform

import android.provider.DocumentsContract
import app.devicecloud.engine.platform.EntryType
import app.devicecloud.engine.platform.MissingCheck
import app.devicecloud.engine.platform.ProbeCache
import app.devicecloud.engine.platform.RootIdentity
import app.devicecloud.engine.platform.SourceEntry
import app.devicecloud.engine.platform.SourceProbe
import app.devicecloud.engine.platform.SourceRef
import java.io.File
import java.io.FileNotFoundException
import java.io.IOException
import java.time.Instant
import kotlinx.coroutines.flow.take
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

@RunWith(RobolectricTestRunner::class)
class SafSourceReaderTest {
    private val world = SafWorld()
    private val provider = world.provider
    private val reader = SafSourceReader(world.context)

    private fun entries(source: SourceRef): List<SourceEntry> = runBlocking { reader.enumerate(source).toList() }

    private fun probe(source: SourceRef, baseline: RootIdentity? = null) =
        runBlocking { reader.probe(source, baseline) }

    private fun baseline(source: SourceRef): RootIdentity = (probe(source) as SourceProbe.Ok).identity

    private fun cache(source: SourceRef) = ProbeCache(mapOf(source to baseline(source)))

    private fun check(source: SourceRef, folder: String, name: String, cache: ProbeCache) =
        runBlocking { reader.confirmMissing(source, folder, setOf(name), cache) }.getValue(name)

    private fun readFails(source: SourceRef, path: String): Boolean =
        runCatching { runBlocking { reader.openRead(source, path) }.close() }.exceptionOrNull() is IOException

    private val unreadableRoot = SourceEntry("", null, null, type = EntryType.UnreadableDirectory)

    @Test
    fun treeIsListedWithRelativePathsSizeAndMtimeInMillisecondsWithoutReadingContent() {
        val source = world.tree("primary:DCIM")
        val mtime = Instant.parse("2026-03-04T05:06:07.123Z")
        world.write("primary:DCIM/a.jpg", "aaa", mtime)
        world.write("primary:DCIM/Camera/b.jpg", "bb", mtime)
        world.write("primary:DCIM/Camera/c.jpg", "c", mtime)

        val found = entries(source).associateBy { it.relativePath }

        assertEquals(setOf("a.jpg", "Camera/b.jpg", "Camera/c.jpg"), found.keys)
        assertEquals(SourceEntry("Camera/b.jpg", 2, mtime), found["Camera/b.jpg"])
        assertEquals(0, provider.opened)
        assertEquals("one listing per folder", listOf("primary:DCIM", "primary:DCIM/Camera"), provider.listed)
        assertEquals(0, provider.openCursors)
    }

    @Test
    fun releasedPermissionIsAccessLostAndNothingIsQueried() {
        val source = world.tree("primary:DCIM")
        world.write("primary:DCIM/a.jpg")
        val baseline = baseline(source)
        val before = provider.queries
        world.revoke(source)

        assertEquals(SourceProbe.AccessLost, probe(source, baseline))
        assertEquals(listOf(unreadableRoot), entries(source))
        assertEquals(before, provider.queries)
    }

    @Test
    fun securityExceptionOfTheProviderIsAccessLost() {
        val source = world.tree("primary:DCIM")
        provider.documentFailure = { SecurityException("Revoked") }

        assertEquals(SourceProbe.AccessLost, probe(source))
    }

    @Test
    fun ejectedCardIsNotFoundEvenIfAnotherWithTheSameLabelIsMounted() {
        val source = world.tree("$SD:Fotos")
        val baseline = baseline(source)
        world.mount("primary", "5E6F-7A8B")

        assertEquals(SourceProbe.NotFound, probe(source, baseline))
    }

    @Test
    fun identityIsTheAuthorityAndTheRootDocumentAndAnotherOneIsChanged() {
        val source = world.tree("primary:DCIM")
        assertEquals(RootIdentity("$LOCAL_AUTHORITY|primary:DCIM"), baseline(source))

        val probe = probe(source, RootIdentity("$LOCAL_AUTHORITY|primary:Other"))

        assertTrue("$probe", probe is SourceProbe.Changed)
    }

    @Test
    fun rootMissingIsNotFound() {
        val source = world.tree("primary:DCIM")
        world.delete("primary:DCIM")

        assertEquals(SourceProbe.NotFound, probe(source))
    }

    @Test
    fun rootTurnedIntoAFileIsNotAnEmptyFolder() {
        val source = world.tree("primary:DCIM")
        world.delete("primary:DCIM")
        world.write("primary:DCIM")

        assertEquals(listOf(unreadableRoot), entries(source))
    }

    @Test
    fun providerThatIsNotLocalIsUnsupportedAndNothingIsRead() {
        val authorities = listOf("com.example.cloud.documents", "com.android.providers.downloads.documents")
        for (authority in authorities) {
            val tree = world.tree("primary:DCIM", authority)
            val document = world.document("primary:DCIM/a.jpg", authority)
            for (source in listOf(tree, document)) {
                assertTrue(reader.accepts(source.clientPath))
                assertEquals(SourceProbe.Unsupported, probe(source))
                assertEquals(listOf(unreadableRoot), entries(source))
                val baseline = ProbeCache(mapOf(source to RootIdentity("$authority|primary:DCIM")))
                assertEquals(MissingCheck.Unknown, check(source, "", "a.jpg", baseline))
                assertTrue(readFails(source, "a.jpg"))
            }
        }
        assertEquals(0, provider.queries)
    }

    @Test
    fun onlyTreeAndDocumentUrisAreAccepted() {
        assertTrue(reader.accepts(world.tree("primary:DCIM").clientPath))
        assertTrue(reader.accepts(world.document("primary:Documents/a.pdf").clientPath))
        for (other in listOf("content://media/external/file", "/storage/emulated/0/DCIM", "file:///sdcard", "")) {
            assertFalse(other, reader.accepts(other))
        }
    }

    @Test
    fun entryMissingFromTheScanButThereAtTheCheckIsPresent() {
        val source = world.tree("primary:DCIM")
        val cache = cache(source)
        assertEquals(emptyList<SourceEntry>(), entries(source))
        world.write("primary:DCIM/a.jpg")

        assertEquals(MissingCheck.Present, check(source, "", "a.jpg", cache))
    }

    @Test
    fun cardEjectedAfterTheScanWithAFailingProviderIsUnknown() {
        val source = world.tree("$SD:Fotos")
        world.write("$SD:Fotos/a.jpg")
        val cache = cache(source)
        assertEquals(1, entries(source).size)
        world.mount("primary")
        provider.documentFailure = { FileNotFoundException("Ejected") }

        assertEquals(SourceProbe.NotFound, probe(source, cache.baseline(source)))
        assertEquals(MissingCheck.Unknown, check(source, "", "a.jpg", cache))
    }

    @Test
    fun singleDocumentIsItsOnlyEntry() {
        world.write("primary:Documents/informe.pdf", "12345")
        val source = world.document("primary:Documents/informe.pdf")

        assertTrue(probe(source) is SourceProbe.Ok)
        assertEquals(listOf(SourceEntry("informe.pdf", 5, SafWorld.MTIME)), entries(source))
        runBlocking { reader.openRead(source, "informe.pdf") }.use { assertEquals("12345", it.stream.reader().readText()) }
        assertTrue(readFails(source, "otro.pdf"))
    }

    @Test
    fun revokedOrDeletedDocumentNeverProducesADeletion() {
        world.write("primary:Documents/revoked.pdf")
        world.write("primary:Documents/deleted.pdf")
        val revoked = world.document("primary:Documents/revoked.pdf")
        val deleted = world.document("primary:Documents/deleted.pdf")
        val revokedCache = cache(revoked)
        val deletedCache = cache(deleted)
        world.revoke(revoked)
        world.delete("primary:Documents/deleted.pdf")

        assertEquals(SourceProbe.AccessLost, probe(revoked))
        assertEquals(SourceProbe.NotFound, probe(deleted))
        assertEquals(MissingCheck.Unknown, check(revoked, "", "revoked.pdf", revokedCache))
        assertEquals(MissingCheck.Unknown, check(deleted, "", "deleted.pdf", deletedCache))
    }

    @Test
    fun virtualDocumentIsMarkedAndCannotBeRead() {
        val source = world.tree("primary:Docs")
        world.write("primary:Docs/plan.gdoc")
        provider.virtual += "primary:Docs/plan.gdoc"

        assertTrue(entries(source).single().virtual)
        assertTrue(readFails(source, "plan.gdoc"))
        assertEquals(0, provider.opened)
    }

    @Test
    fun sizeAndMtimeThatTheProviderDoesNotGiveAreNull() {
        val source = world.tree("primary:DCIM")
        world.write("primary:DCIM/a", "abc")
        provider.withoutMtime += "primary:DCIM/a"
        provider.withoutSize += "primary:DCIM/a"

        val entry = entries(source).single()

        assertNull(entry.size)
        assertNull(entry.mtimeUtc)
        // The plan carries the size of the bytes that are read.
        runBlocking { reader.openRead(source, "a") }.use {
            assertEquals(3L, it.size)
            assertNull(it.mtimeUtc)
        }
    }

    @Test
    fun openReadFindsAFileAgainAfterItsFolderChanged() {
        val source = world.tree("primary:DCIM")
        world.write("primary:DCIM/sub/a")
        runBlocking { reader.openRead(source, "sub/a") }.close()
        world.write("primary:DCIM/sub/b", "new")
        world.delete("primary:DCIM/sub/a")

        runBlocking { reader.openRead(source, "sub/b") }.use { assertEquals(3L, it.size) }
        assertTrue(readFails(source, "sub/a"))
        assertTrue("names are exact", readFails(source, "sub/B"))
        assertEquals(0, provider.openCursors)
    }

    @Test
    fun severalReadsOfAFolderListItOnce() {
        val source = world.tree("primary:DCIM")
        for (name in listOf("a", "b", "c")) world.write("primary:DCIM/sub/$name")

        for (name in listOf("a", "b", "c")) runBlocking { reader.openRead(source, "sub/$name") }.close()

        assertEquals(listOf("primary:DCIM", "primary:DCIM/sub"), provider.listed)
    }

    @Test
    fun aRefusedFolderIsNotListed() {
        val source = world.tree("primary:DCIM")
        world.write("primary:DCIM/a")
        world.write("primary:DCIM/skip/b")
        world.write("primary:DCIM/sub/c")
        val asked = mutableListOf<String>()

        val found = runBlocking {
            reader.enumerate(source) { folder -> asked.add(folder); folder != "skip" }.toList()
        }

        assertEquals(setOf("a", "sub/c"), found.map { it.relativePath }.toSet())
        assertEquals(listOf("primary:DCIM", "primary:DCIM/sub"), provider.listed)
        assertEquals(setOf("skip", "sub"), asked.toSet())
    }

    @Test
    fun stoppingTheCollectionStopsTheListing() {
        val source = world.tree("primary:DCIM")
        world.write("primary:DCIM/a")
        world.write("primary:DCIM/sub/b")

        val first = runBlocking { reader.enumerate(source).take(1).toList() }

        assertEquals(listOf("a"), first.map { it.relativePath })
        assertEquals(listOf("primary:DCIM"), provider.listed)
        assertEquals(0, provider.openCursors)
    }

    @Test
    fun aDeepTreeIsWalkedWithoutRecursion() {
        val source = world.tree("primary:Deep")
        val path = (1..60).joinToString("/") { "d" }
        world.write("primary:Deep/$path/leaf")

        assertEquals(listOf("$path/leaf"), entries(source).map { it.relativePath })
    }

    @Test
    fun listedFolderThatIsNoLongerAFolderIsUnknown() {
        val source = world.tree("primary:DCIM")
        world.write("primary:DCIM/sub/a")
        val cache = cache(source)
        world.delete("primary:DCIM/sub/a")
        provider.duringNextListing("primary:DCIM/sub") {
            File(provider.file("primary:DCIM"), "sub").deleteRecursively()
            world.write("primary:DCIM/sub")
        }

        assertEquals(MissingCheck.Unknown, check(source, "sub", "a", cache))
    }

    @Test
    fun aFolderThatTheProviderListsEmptyGivesNoDeletion() {
        val source = world.tree("primary:DCIM")
        world.write("primary:DCIM/sub/a")
        val cache = cache(source)
        provider.silentlyEmpty += "primary:DCIM/sub"

        assertEquals(MissingCheck.EmptyFolder, check(source, "sub", "a", cache))
    }

    @Test
    fun aFolderEmptiedButNotDeletedGivesNoDeletion() {
        val source = world.tree("primary:DCIM")
        world.write("primary:DCIM/sub/a")
        world.write("primary:DCIM/other")
        val cache = cache(source)
        world.delete("primary:DCIM/sub/a")

        assertEquals(MissingCheck.EmptyFolder, check(source, "sub", "a", cache))
    }

    @Test
    fun anAncestorThatListsEmptyIsNoEvidenceThatTheFolderIsGone() {
        val source = world.tree("primary:DCIM")
        world.write("primary:DCIM/top/sub/a")
        world.write("primary:DCIM/other")
        val cache = cache(source)
        provider.silentlyEmpty += "primary:DCIM/top"

        assertEquals(MissingCheck.EmptyFolder, check(source, "top/sub", "a", cache))
    }

    @Test
    fun aDeletedFolderIsMissingWhenItsAncestorListsSomethingElse() {
        val source = world.tree("primary:DCIM")
        world.write("primary:DCIM/top/sub/a")
        world.write("primary:DCIM/top/other")
        val cache = cache(source)
        world.delete("primary:DCIM/top/sub")

        assertEquals(MissingCheck.Missing, check(source, "top/sub", "a", cache))
    }

    @Test
    fun aPickedDocumentIsASingleDocumentAndAFolderIsNot() {
        assertTrue(reader.isSingleDocument(world.document("primary:Documents/a.pdf")))
        assertFalse(reader.isSingleDocument(world.tree("primary:DCIM")))
    }
}
