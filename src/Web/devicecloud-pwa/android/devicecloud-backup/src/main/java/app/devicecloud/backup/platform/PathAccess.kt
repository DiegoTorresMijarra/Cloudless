package app.devicecloud.backup.platform

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import android.os.Environment
import android.os.ParcelFileDescriptor
import android.os.Process
import android.os.storage.StorageManager
import android.system.ErrnoException
import android.system.Os
import android.system.OsConstants
import android.system.StructStat
import java.io.File
import java.io.FileDescriptor
import java.io.IOException
import java.io.InputStream
import java.nio.file.Files
import java.time.Instant

internal enum class PathKind { File, Folder, Link, Other }

/** What `lstat` or `fstat` tell about a path. */
internal class PathStat(val kind: PathKind, val device: Long, val inode: Long, val size: Long, val mtime: Instant?)

/** An open file and what `fstat` told about its descriptor. */
internal class OpenedFile(val stream: InputStream, val stat: PathStat)

/** The calls of [PathSourceReader] to the system. */
internal open class PathAccess(private val context: Context) {
    /** The id of the Android user profile of the app. */
    open fun userId(): Int = Process.myUid() / UIDS_PER_USER

    /** All files access (API 30+) or legacy storage with its permission (API 29). */
    open fun canRead(): Boolean {
        val modern = Build.VERSION.SDK_INT >= Build.VERSION_CODES.R
        return grantsAccess(
            Build.VERSION.SDK_INT,
            allFiles = modern && Environment.isExternalStorageManager(),
            legacy = !modern && Environment.isExternalStorageLegacy(),
            readPermission = context.checkSelfPermission(Manifest.permission.READ_EXTERNAL_STORAGE) ==
                PackageManager.PERMISSION_GRANTED,
        )
    }

    /** The id of the mounted volume that holds [path] (its UUID or `primary`), or null. */
    open fun volume(path: String): String? {
        val manager = context.getSystemService(StorageManager::class.java) ?: return null
        val volume = manager.getStorageVolume(File(path)) ?: return null
        val mounted = volume.state == Environment.MEDIA_MOUNTED || volume.state == Environment.MEDIA_MOUNTED_READ_ONLY
        if (!mounted) return null
        return volume.uuid ?: "primary".takeIf { volume.isPrimary }
    }

    /** The folder of the mounted volume [volumeId] (`primary`, `home` or a UUID), or null. */
    open fun root(volumeId: String): String? {
        val manager = context.getSystemService(StorageManager::class.java) ?: return null
        val primary = volumeId == "primary" || volumeId == "home"
        val volume = manager.storageVolumes.firstOrNull { if (primary) it.isPrimary else it.uuid == volumeId }
            ?: return null
        if (volume.state != Environment.MEDIA_MOUNTED && volume.state != Environment.MEDIA_MOUNTED_READ_ONLY) return null
        val folder = when {
            primary -> Environment.getExternalStorageDirectory().path
            Build.VERSION.SDK_INT >= Build.VERSION_CODES.R -> volume.directory?.path ?: return null
            else -> "/storage/$volumeId"
        }
        return if (volumeId == "home") "$folder/Documents" else folder
    }

    open fun canonical(path: String): String = File(path).canonicalPath

    /** `lstat`: null when the path does not exist; throws [IOException] when it cannot be examined. */
    open fun stat(path: String): PathStat? = try {
        stat(Os.lstat(path))
    } catch (error: ErrnoException) {
        if (error.errno != OsConstants.ENOENT && error.errno != OsConstants.ENOTDIR) {
            throw IOException("Cannot examine a path", error)
        }
        null
    }

    /** The names in a folder, or null when it cannot be listed. */
    open fun list(path: String): Array<String>? = try {
        // java.nio keeps the bytes of each name: what is not valid UTF-8 is replaced when it is decoded.
        Files.newDirectoryStream(File(path).toPath()).use { names -> names.map { it.fileName.toString() }.toTypedArray() }
    } catch (_: IOException) {
        null
    }

    /** Opens a regular file without following a link; throws [IOException]. */
    open fun open(path: String): OpenedFile {
        var descriptor: FileDescriptor? = null
        try {
            // Without O_NONBLOCK, a FIFO put in the place of the file would block the open forever.
            val flags = OsConstants.O_RDONLY or OsConstants.O_NOFOLLOW or OsConstants.O_NONBLOCK
            val opened = Os.open(path, flags, 0).also { descriptor = it }
            val stat = stat(Os.fstat(opened))
            if (stat.kind != PathKind.File) throw IOException("Not a regular file")
            // The copy owns itself and is closed with the stream; FileInputStream would not close the original.
            val owned = ParcelFileDescriptor.dup(opened)
            return OpenedFile(ParcelFileDescriptor.AutoCloseInputStream(owned), stat)
        } catch (error: ErrnoException) {
            throw IOException("Cannot open a file", error)
        } finally {
            descriptor?.let { runCatching { Os.close(it) } }
        }
    }

    private fun stat(stat: StructStat): PathStat {
        val kind = when {
            OsConstants.S_ISREG(stat.st_mode) -> PathKind.File
            OsConstants.S_ISDIR(stat.st_mode) -> PathKind.Folder
            OsConstants.S_ISLNK(stat.st_mode) -> PathKind.Link
            else -> PathKind.Other
        }
        val millis = stat.st_mtim.tv_sec * 1000 + stat.st_mtim.tv_nsec / 1_000_000
        return PathStat(kind, stat.st_dev, stat.st_ino, stat.st_size, Instant.ofEpochMilli(millis))
    }

    companion object {
        private const val UIDS_PER_USER = 100_000

        fun grantsAccess(sdk: Int, allFiles: Boolean, legacy: Boolean, readPermission: Boolean): Boolean =
            if (sdk >= Build.VERSION_CODES.R) allFiles else legacy && readPermission
    }
}
