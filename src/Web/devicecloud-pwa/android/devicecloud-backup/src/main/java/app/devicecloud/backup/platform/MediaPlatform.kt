package app.devicecloud.backup.platform

import java.io.Closeable
import java.io.InputStream

/** What the media permissions let the app see (§4.3). */
internal enum class MediaAccess { Full, Partial, Denied }

/** One row of MediaStore; [folder] is its `RELATIVE_PATH` without leading or trailing `/`. */
internal data class MediaRow(
    val id: Long,
    val folder: String,
    val name: String,
    val size: Long?,
    val dateModified: Long?,
    val dateAdded: Long?,
    val pending: Boolean,
)

/** A query read row by row. Fewer rows than [count] mean that the listing was cut short. */
internal interface MediaRows : Closeable {
    val count: Int

    fun next(): MediaRow?
}

internal class OpenedMedia(val stream: InputStream, val size: Long?)

/**
 * What [MediaStoreSourceReader] needs from the device: MediaStore, the media permissions and the folders
 * of each volume on disk. Every method may throw; `null` means that the provider or the disk gave no
 * listing.
 */
internal interface MediaPlatform {
    fun access(): MediaAccess

    /** MediaStore gives the originals of other applications' media, with their location. */
    fun originalsReadable(): Boolean

    /** Mounted external volumes, as MediaStore names them. */
    fun volumes(): Set<String>

    /** Identity of the MediaStore database of the volume; on API 29 the same for every volume (§4.5). */
    fun version(volume: String): String

    /** Media files can be listed by path: API 30+, or API 29 with legacy storage (§4.6). */
    fun directFileAccess(): Boolean

    /** The images and videos of the volume. */
    fun media(volume: String): MediaRows?

    /** Every indexed row of one folder, of any type, pending ones included; only those of [name] if given. */
    fun folderRows(volume: String, folder: String, name: String? = null): MediaRows?

    /** Names in the folder on disk (`""` is the root of the volume). */
    fun list(volume: String, folder: String): List<String>?

    fun isDirectory(volume: String, path: String): Boolean

    /**
     * What the file system says about this exact path, not what the index shows: false only if nothing has
     * that name, null for any other answer than "it is there".
     */
    fun exists(volume: String, path: String): Boolean?

    /** The row with that id, if the listing of its folder would still show it. */
    fun row(volume: String, id: Long): MediaRows?

    fun open(volume: String, id: Long): OpenedMedia
}
