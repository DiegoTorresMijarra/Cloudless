package app.devicecloud.backup.platform

import android.Manifest
import android.content.ContentResolver
import android.content.ContentUris
import android.content.Context
import android.content.pm.PackageManager
import android.database.Cursor
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Environment
import android.os.ParcelFileDescriptor
import android.os.storage.StorageManager
import android.provider.MediaStore
import android.system.ErrnoException
import android.system.Os
import android.system.OsConstants
import android.provider.MediaStore.Files.FileColumns
import java.io.File
import java.io.IOException

private val PROJECTION = arrayOf(
    FileColumns._ID,
    FileColumns.RELATIVE_PATH,
    FileColumns.DISPLAY_NAME,
    FileColumns.SIZE,
    FileColumns.DATE_MODIFIED,
    FileColumns.DATE_ADDED,
    FileColumns.IS_PENDING,
    FileColumns.DATA,
)

internal class AndroidMediaPlatform(private val context: Context) : MediaPlatform {
    private val resolver: ContentResolver get() = context.contentResolver

    override fun access(): MediaAccess {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU) {
            return if (granted(Manifest.permission.READ_EXTERNAL_STORAGE)) MediaAccess.Full else MediaAccess.Denied
        }
        val images = granted(Manifest.permission.READ_MEDIA_IMAGES)
        val videos = granted(Manifest.permission.READ_MEDIA_VIDEO)
        val selected = Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE &&
            granted(Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED)
        return when {
            images && videos -> MediaAccess.Full
            images || videos || selected -> MediaAccess.Partial
            else -> MediaAccess.Denied
        }
    }

    // Since API 34 MediaStore also gives them to whoever has access to all files; before, only the permission does.
    override fun originalsReadable(): Boolean = granted(Manifest.permission.ACCESS_MEDIA_LOCATION) ||
        Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE && Environment.isExternalStorageManager()

    private fun granted(permission: String) =
        context.checkSelfPermission(permission) == PackageManager.PERMISSION_GRANTED

    override fun volumes(): Set<String> = MediaStore.getExternalVolumeNames(context)

    override fun version(volume: String): String =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            MediaStore.getVersion(context, volume)
        } else {
            MediaStore.getVersion(context)
        }

    override fun directFileAccess(): Boolean =
        Build.VERSION.SDK_INT >= Build.VERSION_CODES.R || Environment.isExternalStorageLegacy()

    override fun media(volume: String): MediaRows? = resolver.query(
        collection(volume),
        PROJECTION,
        "${FileColumns.MEDIA_TYPE} IN (?, ?)",
        arrayOf(FileColumns.MEDIA_TYPE_IMAGE.toString(), FileColumns.MEDIA_TYPE_VIDEO.toString()),
        // A stable order: rows do not move while the cursor window advances.
        FileColumns._ID,
    )?.let(::CursorRows)

    override fun folderRows(volume: String, folder: String, name: String?): MediaRows? {
        val arguments = mutableListOf<String>()
        var selection = if (folder.isEmpty()) {
            "(${FileColumns.RELATIVE_PATH} IS NULL OR ${FileColumns.RELATIVE_PATH} IN ('', '/'))"
        } else {
            arguments += "$folder/"
            "${FileColumns.RELATIVE_PATH} = ? COLLATE NOCASE"
        }
        if (name != null) {
            arguments += name
            selection += " AND ${FileColumns.DISPLAY_NAME} = ? COLLATE NOCASE"
        }
        val cursor = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            val query = Bundle().apply {
                putString(ContentResolver.QUERY_ARG_SQL_SELECTION, selection)
                putStringArray(ContentResolver.QUERY_ARG_SQL_SELECTION_ARGS, arguments.toTypedArray())
                putInt(MediaStore.QUERY_ARG_MATCH_PENDING, MediaStore.MATCH_INCLUDE)
            }
            resolver.query(collection(volume), PROJECTION, query, null)
        } else {
            resolver.query(withPending(collection(volume)), PROJECTION, selection, arguments.toTypedArray(), null)
        }
        return cursor?.let(::CursorRows)
    }

    // The collection, not the item: its query leaves out what is pending or in the trash.
    override fun row(volume: String, id: Long): MediaRows? = resolver.query(
        collection(volume),
        PROJECTION,
        "${FileColumns._ID} = ?",
        arrayOf(id.toString()),
        null,
    )?.let(::CursorRows)

    // The only way of API 29 to see pending items; QUERY_ARG_MATCH_PENDING replaces it since API 30.
    @Suppress("DEPRECATION")
    private fun withPending(uri: Uri) = MediaStore.setIncludePending(uri)

    private fun collection(volume: String) = MediaStore.Files.getContentUri(volume)

    override fun list(volume: String, folder: String): List<String>? = file(volume, folder)?.list()?.toList()

    override fun isDirectory(volume: String, path: String): Boolean = file(volume, path)?.isDirectory == true

    override fun exists(volume: String, path: String): Boolean? {
        val file = file(volume, path) ?: return null
        return try {
            Os.lstat(file.path)
            true
        } catch (failure: ErrnoException) {
            if (failure.errno == OsConstants.ENOENT) false else null
        }
    }

    private fun file(volume: String, path: String): File? =
        root(volume)?.let { if (path.isEmpty()) it else File(it, path) }

    private fun root(volume: String): File? = when {
        Build.VERSION.SDK_INT >= Build.VERSION_CODES.R ->
            context.getSystemService(StorageManager::class.java).storageVolumes
                .firstOrNull { it.mediaStoreVolumeName == volume }?.directory

        volume == MediaStore.VOLUME_EXTERNAL_PRIMARY -> Environment.getExternalStorageDirectory()
        // API 29 does not tell the folder of a volume: it is mounted under its UUID.
        else -> context.getSystemService(StorageManager::class.java).storageVolumes
            .firstNotNullOfOrNull { card -> card.uuid?.takeIf { it.lowercase() == volume } }
            ?.let { File("/storage", it) }
    }

    override fun open(volume: String, id: Long): OpenedMedia {
        // The original or nothing: without ACCESS_MEDIA_LOCATION MediaStore would hand out a copy with the location
        // blanked, and refuses instead when asked this way. It refuses every item it does not know to be exempt,
        // whether or not the item has a location.
        val item = MediaStore.setRequireOriginal(ContentUris.withAppendedId(collection(volume), id))
        val descriptor = resolver.openFileDescriptor(item, "r")
            ?: throw IOException("MediaStore gave no descriptor")
        // statSize is the fstat of the descriptor that will be read.
        val size = descriptor.statSize.takeIf { it >= 0 }
        return OpenedMedia(ParcelFileDescriptor.AutoCloseInputStream(descriptor), size)
    }

    /** The columns in the order of [PROJECTION]. */
    private class CursorRows(private val cursor: Cursor) : MediaRows {
        override val count: Int get() = cursor.count

        override fun next(): MediaRow? {
            if (!cursor.moveToNext()) return null
            return MediaRow(
                id = cursor.getLong(0),
                folder = cursor.getString(1).orEmpty().trim('/'),
                name = cursor.getString(2) ?: File(checkNotNull(cursor.getString(7)) { "Media without a name" }).name,
                size = longOrNull(3),
                dateModified = longOrNull(4),
                dateAdded = longOrNull(5),
                pending = cursor.getInt(6) == 1,
            )
        }

        private fun longOrNull(column: Int) = if (cursor.isNull(column)) null else cursor.getLong(column)

        override fun close() = cursor.close()
    }
}
