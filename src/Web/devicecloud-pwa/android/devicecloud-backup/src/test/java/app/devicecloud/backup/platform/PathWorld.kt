package app.devicecloud.backup.platform

import androidx.test.core.app.ApplicationProvider
import app.devicecloud.engine.platform.SourceRef
import app.devicecloud.engine.platform.contract.ListingFailure
import java.io.File
import java.io.IOException
import java.nio.file.Files
import java.nio.file.LinkOption
import java.nio.file.NoSuchFileException
import java.nio.file.NotDirectoryException
import java.nio.file.Path
import java.nio.file.attribute.FileTime
import java.nio.file.attribute.PosixFilePermission
import java.time.Instant

/** A storage volume on the disk of the host, with a source folder `Documents`. */
internal class PathWorld {
    val volumeRoot: File = Files.createTempDirectory("volume").toFile().canonicalFile
    val root = File(volumeRoot, "Documents").apply { mkdirs() }
    val source = SourceRef(root.path)
    val access = FakePathAccess(volumeRoot)

    fun file(path: String) = File(root, path)

    fun write(path: String, content: ByteArray = path.toByteArray(), mtime: Instant = MTIME) =
        write(file(path), content, mtime)

    fun write(file: File, content: ByteArray, mtime: Instant = MTIME) {
        file.parentFile?.mkdirs()
        file.writeBytes(content)
        Files.setLastModifiedTime(file.toPath(), FileTime.from(mtime))
    }

    /** The old folder stays on the disk, so that its inode cannot be given to the new one. */
    fun recreateRoot() {
        check(root.renameTo(File(volumeRoot, "old-${System.nanoTime()}")))
        check(root.mkdir())
    }

    companion object {
        val MTIME: Instant = Instant.parse("2026-03-04T05:06:07Z")
    }
}

/** The system calls over `java.nio`, with the faults that the tests inject. */
internal class FakePathAccess(private val volumeRoot: File) :
    PathAccess(ApplicationProvider.getApplicationContext()) {
    var granted = true
    var mounted = true

    /** What `getStorageVolume` says: `primary` or the UUID of a card. */
    var volumeId = "primary"

    /** Added to every inode and device number, as a new mount of a FAT volume does. */
    var inodeShift = 0L
    var deviceShift = 0L
    var failStat = emptySet<String>()
    var aliases = emptyMap<String, String>()
    val failListings = HashMap<String, ListingFailure>()

    /** Names that a listing gives for a folder, as if the platform could not decode them. */
    val extraNames = HashMap<String, List<String>>()
    private val hooks = HashMap<String, () -> Unit>()

    fun afterNextListing(path: String, action: () -> Unit) {
        hooks[path] = action
    }

    override fun userId() = 0

    override fun canRead() = granted

    override fun volume(path: String): String? =
        volumeId.takeIf { mounted && (path == volumeRoot.path || path.startsWith(volumeRoot.path + "/")) }

    override fun canonical(path: String): String {
        val alias = aliases.entries.firstOrNull { path == it.key || path.startsWith(it.key + "/") }
        return super.canonical(if (alias == null) path else alias.value + path.removePrefix(alias.key))
    }

    override fun stat(path: String): PathStat? {
        if (path in failStat) throw IOException("Injected stat failure")
        return try {
            read(File(path).toPath())
        } catch (_: NoSuchFileException) {
            null
        } catch (_: NotDirectoryException) {
            null
        } catch (error: java.nio.file.FileSystemException) {
            if (error.reason?.contains("Not a directory") == true) null else throw error
        }
    }

    private fun read(path: Path): PathStat {
        val values = Files.readAttributes(path, "unix:mode,ino,dev,size,lastModifiedTime", LinkOption.NOFOLLOW_LINKS)
        val kind = when ((values["mode"] as Int) and 0xF000) {
            0x8000 -> PathKind.File
            0x4000 -> PathKind.Folder
            0xA000 -> PathKind.Link
            else -> PathKind.Other
        }
        return PathStat(
            kind,
            values["dev"] as Long + deviceShift,
            values["ino"] as Long + inodeShift,
            values["size"] as Long,
            Instant.ofEpochMilli((values["lastModifiedTime"] as FileTime).toMillis()),
        )
    }

    override fun list(path: String): Array<String>? {
        val names = when (failListings[path]) {
            null -> File(path).list()?.plus(extraNames[path].orEmpty())
            ListingFailure.NullFileList -> null
            ListingFailure.SecurityError -> throw SecurityException("Injected")
            else -> throw IllegalStateException("Injected")
        }
        hooks.remove(path)?.invoke()
        return names
    }

    override fun open(path: String): OpenedFile {
        val stat = stat(path) ?: throw IOException("No such file")
        if (stat.kind != PathKind.File) throw IOException("Not a regular file")
        return OpenedFile(Files.newInputStream(File(path).toPath(), LinkOption.NOFOLLOW_LINKS), stat)
    }
}
