package app.devicecloud.backup.platform

import android.content.Context
import java.io.File
import java.io.IOException
import java.io.InputStream
import java.time.Instant

internal enum class PathKind { File, Folder, Link, Other }

/** What `lstat` or `fstat` tell about a path. */
internal class PathStat(val kind: PathKind, val device: Long, val inode: Long, val size: Long, val mtime: Instant?)

/** An open file and what `fstat` told about its descriptor. */
internal class OpenedFile(val stream: InputStream, val stat: PathStat)

/** The calls of [PathSourceReader] to the system. */
internal open class PathAccess(private val context: Context) {
    /** The id of the Android user profile of the app. */
    open fun userId(): Int = TODO()

    /** All files access (API 30+) or legacy storage with its permission (API 29). */
    open fun canRead(): Boolean = TODO()

    /** The id of the mounted volume that holds [path] (its UUID or `primary`), or null. */
    open fun volume(path: String): String? = TODO()

    open fun canonical(path: String): String = File(path).canonicalPath

    /** `lstat`: null when the path does not exist; throws [IOException] when it cannot be examined. */
    open fun stat(path: String): PathStat? = TODO()

    /** The names in a folder, or null when it cannot be listed. */
    open fun list(path: String): Array<String>? = TODO()

    /** Opens a regular file without following a link; throws [IOException]. */
    open fun open(path: String): OpenedFile = TODO()

    companion object {
        fun grantsAccess(sdk: Int, allFiles: Boolean, legacy: Boolean, readPermission: Boolean): Boolean = false
    }
}
