package app.devicecloud.backup.platform

import android.content.Context
import android.database.Cursor
import android.net.Uri
import android.os.Environment
import android.os.ParcelFileDescriptor
import android.os.storage.StorageManager

/** The system calls of [SafSourceReader], as one seam for the tests. */
internal open class DocumentsAccess(context: Context) {
    private val resolver = context.applicationContext.contentResolver
    private val storage = context.applicationContext.getSystemService(StorageManager::class.java)

    open fun query(uri: Uri, projection: Array<String>): Cursor? = resolver.query(uri, projection, null, null, null)

    /** Whether there is a persisted read permission for exactly this URI, compared byte by byte (N7). */
    open fun canRead(uri: String): Boolean =
        resolver.persistedUriPermissions.any { it.isReadPermission && it.uri.toString() == uri }

    /**
     * Whether the volume that [rootId] names is mounted. The ids of the local storage provider are
     * `<volume>:<path>`, with `primary` or the UUID of the volume; `home` is its shortcut to the
     * documents folder of the primary volume.
     */
    open fun isMounted(rootId: String): Boolean = storage.storageVolumes.any { volume ->
        val named = if (rootId == PRIMARY || rootId == HOME) volume.isPrimary else volume.uuid == rootId
        named && (volume.state == Environment.MEDIA_MOUNTED || volume.state == Environment.MEDIA_MOUNTED_READ_ONLY)
    }

    open fun openDescriptor(uri: Uri): ParcelFileDescriptor? = resolver.openFileDescriptor(uri, "r")

    private companion object {
        const val PRIMARY = "primary"
        const val HOME = "home"
    }
}
