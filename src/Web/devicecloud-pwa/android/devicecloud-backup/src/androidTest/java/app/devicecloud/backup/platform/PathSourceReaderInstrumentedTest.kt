package app.devicecloud.backup.platform

import android.system.Os
import androidx.test.ext.junit.runners.AndroidJUnit4
import app.devicecloud.engine.platform.EntryType
import app.devicecloud.engine.platform.MissingCheck
import app.devicecloud.engine.platform.ProbeCache
import app.devicecloud.engine.platform.RootIdentity
import app.devicecloud.engine.platform.SourceProbe
import app.devicecloud.engine.platform.SourceRef
import java.io.File
import java.io.IOException
import java.time.Instant
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith

/** The real system calls of the reader: canonical roots, links, FIFOs, cards and other profiles. */
@RunWith(AndroidJUnit4::class)
class PathSourceReaderInstrumentedTest {
    private val reader = PathSourceReader(PathDevice.context)
    private val mtime = Instant.parse("2026-03-04T05:06:07.123Z")

    @Before
    fun emptyRoot() = PathDevice.emptyRoot()

    private fun write(path: String) = SafDevice.write(File(PathDevice.root, path), path.toByteArray(), mtime)

    private fun entries(source: SourceRef = PathDevice.source) = runBlocking { reader.enumerate(source).toList() }

    private fun probe(source: SourceRef = PathDevice.source, baseline: RootIdentity? = null) =
        runBlocking { reader.probe(source, baseline) }

    private fun identity(source: SourceRef = PathDevice.source): RootIdentity {
        val probe = probe(source)
        assertTrue("$probe", probe is SourceProbe.Ok)
        return (probe as SourceProbe.Ok).identity
    }

    @Test
    fun theSdcardAliasIsTheCanonicalRoot() {
        write("a.txt")
        val alias = SourceRef("/sdcard/Documents/dc-path")

        assertEquals(identity(), identity(alias))
        assertEquals(listOf("a.txt"), entries(alias).map { it.relativePath })
        assertEquals(mtime, entries(alias).single().mtimeUtc)
    }

    @Test
    fun aRecreatedFolderChangesItsIdentity() {
        val baseline = identity()

        PathDevice.recreateRoot()

        assertTrue(probe(baseline = baseline) is SourceProbe.Changed)
    }

    @Test
    fun aSingleFileIsRead() {
        write("report.pdf")
        val file = SourceRef(File(PathDevice.root, "report.pdf").path)

        assertEquals(listOf("report.pdf"), entries(file).map { it.relativePath })
        runBlocking { reader.openRead(file, "report.pdf") }.use {
            assertEquals("report.pdf", it.stream.readBytes().decodeToString())
            assertEquals(mtime, it.mtimeUtc)
        }
    }

    /** The shared storage may refuse FIFOs; where it takes one, it is neither listed nor opened. */
    @Test
    fun aFifoIsNotListedNorOpened() {
        write("a.txt")
        val pipe = File(PathDevice.root, "pipe")
        assumeTrue("This storage does not take FIFOs", runCatching { Os.mkfifo(pipe.path, 0b110_000_000) }.isSuccess)

        assertEquals(listOf("a.txt"), entries().map { it.relativePath })
        val failure = runCatching { runBlocking { reader.openRead(PathDevice.source, "pipe") } }.exceptionOrNull()
        assertTrue("$failure", failure is IOException)
    }

    @Test
    fun theFoldersOfTheAppAreNeverListed() {
        val own = listOf("Android/data/app.devicecloud.android", "Android/media/app.devicecloud.android")
            .map { File(PathDevice.storage, it) }
        try {
            own.forEach {
                SafDevice.shell("mkdir -p ${it.path}")
                SafDevice.shell("touch ${it.path}/own.bin")
            }

            val found = entries(SourceRef(PathDevice.storage.path))

            assertTrue("$found", found.none { it.relativePath.contains("app.devicecloud.android/") })
            assertTrue(found.none { it.type == EntryType.File && it.relativePath.endsWith("own.bin") })
        } finally {
            own.forEach { SafDevice.shell("rm -rf ${it.path}") }
        }
    }

    @Test
    fun aPathOfAnotherProfileIsNotFound() {
        val id = Regex("created user id (\\d+)").find(SafDevice.shell("pm create-user dc-path"))?.groupValues?.get(1)
        assumeTrue("This device cannot create users", id != null)
        try {
            assertEquals(SourceProbe.NotFound, probe(SourceRef("/storage/emulated/$id/Documents")))
        } finally {
            SafDevice.shell("pm remove-user $id")
        }
    }

    /** A removable card, as a virtual disk of the emulator, ejected after the enumeration. */
    @Test
    fun anEjectedCardIsNotFoundAndItsFilesAreUnknown() {
        SafDevice.shell("sm set-virtual-disk true")
        try {
            val disk = runCatching {
                SafDevice.await("a virtual disk") {
                    SafDevice.shell("sm list-disks").trim().lines().firstOrNull { it.startsWith("disk:") }
                }
            }.getOrNull()
            assumeTrue("This device cannot create a virtual disk", disk != null)
            SafDevice.shell("sm partition $disk public")
            val (id, uuid) = SafDevice.await("a public volume") {
                SafDevice.shell("sm list-volumes public").lines().map { it.trim().split(' ') }
                    .firstOrNull { it.size == 3 && it[1] == "mounted" }?.let { it[0] to it[2] }
            }
            val folder = SourceRef("/storage/$uuid/Fotos")
            val file = SourceRef("/storage/$uuid/a.jpg")
            SafDevice.shell("mkdir -p ${folder.clientPath}")
            SafDevice.shell("touch ${file.clientPath}")
            SafDevice.await("the card to be readable") { probe(file).takeIf { it is SourceProbe.Ok } }
            val baselines = mapOf(folder to identity(folder), file to identity(file))

            SafDevice.shell("sm unmount $id")
            SafDevice.await("the card to go away") { probe(file).takeIf { it == SourceProbe.NotFound } }

            assertEquals(SourceProbe.NotFound, probe(folder, baselines[folder]))
            val check = runBlocking { reader.confirmMissing(file, "", setOf("a.jpg"), ProbeCache(baselines)) }
            assertEquals(mapOf("a.jpg" to MissingCheck.Unknown), check)
        } finally {
            SafDevice.shell("sm set-virtual-disk false")
        }
    }
}
