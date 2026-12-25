package app.devicecloud.backup.platform

import android.content.ContentProvider
import android.content.ContentValues
import android.database.Cursor
import android.database.MatrixCursor
import android.net.Uri
import android.os.Bundle
import android.os.ParcelFileDescriptor
import android.provider.DocumentsContract
import android.provider.DocumentsContract.Document
import app.devicecloud.engine.platform.contract.ListingFailure
import java.io.File
import java.io.FileNotFoundException

/**
 * A documents provider over real folders, one per volume, that answers as the local storage provider
 * of Android does: ids `<volume>:<path>`, a null cursor for a missing document and an empty listing for
 * a file. A `ContentProvider` and not a `DocumentsProvider`, so that it can also fail as no real one does.
 */
internal class FakeStorageProvider : ContentProvider() {
    /** Folder of each mounted volume. */
    val volumes = mutableMapOf<String, File>()
    val listingFailures = mutableMapOf<String, ListingFailure>()
    /** Folders whose listing fails as the real provider does: an empty cursor without `EXTRA_ERROR`. */
    val silentlyEmpty = mutableSetOf<String>()
    val virtual = mutableSetOf<String>()
    val withoutMtime = mutableSetOf<String>()
    val withoutSize = mutableSetOf<String>()

    /** Id that the document query gives instead of the one asked for. */
    val otherIds = mutableMapOf<String, String>()
    var documentFailure: (() -> Throwable)? = null

    var queries = 0
        private set
    var opened = 0
        private set
    val listed = mutableListOf<String>()
    private val cursors = mutableListOf<MatrixCursor>()
    private val pendingActions = mutableMapOf<String, () -> Unit>()

    val openCursors: Int get() = cursors.count { !it.isClosed }

    fun duringNextListing(id: String, action: () -> Unit) {
        pendingActions[id] = action
    }

    fun file(id: String): File {
        val root = volumes[id.substringBefore(':')] ?: throw FileNotFoundException("No volume of $id")
        val path = id.substringAfter(':')
        return if (path.isEmpty()) root else File(root, path)
    }

    private fun existing(id: String): File =
        file(id).takeIf { it.exists() } ?: throw FileNotFoundException("No document $id")

    override fun onCreate(): Boolean = true

    override fun query(
        uri: Uri,
        projection: Array<String>?,
        selection: String?,
        selectionArgs: Array<String>?,
        sortOrder: String?,
    ): Cursor? {
        queries++
        val id = DocumentsContract.getDocumentId(uri)
        val columns = requireNotNull(projection)
        return if (uri.lastPathSegment == "children") children(id, columns) else document(id, columns)
    }

    private fun document(id: String, columns: Array<String>): Cursor? {
        documentFailure?.let { throw it() }
        val file = runCatching { existing(id) }.getOrNull() ?: return null
        return cursor(columns).also { add(it, otherIds[id] ?: id, file) }
    }

    private fun children(id: String, columns: Array<String>): Cursor? {
        listed += id
        val failure = listingFailures[id]
        when (failure) {
            ListingFailure.Exception -> throw IllegalStateException("Injected failure")
            ListingFailure.SecurityError -> throw SecurityException("Injected failure")
            ListingFailure.NullCursor -> return null
            else -> Unit
        }
        val folder = runCatching { existing(id) }.getOrNull() ?: return null
        val result = cursor(columns)
        val children = folder.listFiles().orEmpty().sortedBy { it.name }
        // A partial answer: an error or a listing still loading does not have every child.
        val given = if (failure == null && id !in silentlyEmpty) children else children.take(0)
        for (child in given) {
            add(result, if (id.endsWith(':')) id + child.name else "$id/${child.name}", child)
        }
        when (failure) {
            ListingFailure.ProviderError ->
                result.extras = Bundle().apply { putString(DocumentsContract.EXTRA_ERROR, "Injected") }
            ListingFailure.ProviderLoading ->
                result.extras = Bundle().apply { putBoolean(DocumentsContract.EXTRA_LOADING, true) }
            else -> Unit
        }
        pendingActions.remove(id)?.invoke()
        return result
    }

    private fun cursor(columns: Array<String>) = MatrixCursor(columns).also { cursors += it }

    private fun add(cursor: MatrixCursor, id: String, file: File) {
        val row = cursor.newRow()
        val isVirtual = id in virtual
        row.add(Document.COLUMN_DOCUMENT_ID, id)
        row.add(Document.COLUMN_DISPLAY_NAME, file.name)
        row.add(Document.COLUMN_MIME_TYPE, if (file.isDirectory) Document.MIME_TYPE_DIR else "text/plain")
        row.add(Document.COLUMN_SIZE, if (file.isDirectory || id in withoutSize) null else file.length())
        row.add(Document.COLUMN_LAST_MODIFIED, if (id in withoutMtime) null else file.lastModified())
        row.add(Document.COLUMN_FLAGS, if (isVirtual) Document.FLAG_VIRTUAL_DOCUMENT else 0)
    }

    override fun openFile(uri: Uri, mode: String): ParcelFileDescriptor {
        opened++
        return ParcelFileDescriptor.open(existing(DocumentsContract.getDocumentId(uri)), ParcelFileDescriptor.MODE_READ_ONLY)
    }

    override fun getType(uri: Uri): String? = null

    override fun insert(uri: Uri, values: ContentValues?): Uri? = null

    override fun delete(uri: Uri, selection: String?, selectionArgs: Array<String>?): Int = 0

    override fun update(uri: Uri, values: ContentValues?, selection: String?, selectionArgs: Array<String>?): Int = 0
}
