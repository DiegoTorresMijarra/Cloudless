package app.devicecloud.backup.platform

import android.content.Context
import android.database.Cursor
import android.database.MatrixCursor
import android.net.Uri
import android.os.Bundle
import android.provider.DocumentsContract
import app.devicecloud.engine.platform.contract.ListingFailure

/** The real system calls, with the failures that the local provider cannot be made to give. */
internal class FaultyDocumentsAccess(context: Context) : DocumentsAccess(context) {
    val listingFailures = mutableMapOf<String, ListingFailure>()
    var documentFailure = false
    var mounted = true

    /** Id that the query of a document gives instead of its own. */
    val otherIds = mutableMapOf<String, String>()
    private val pendingActions = mutableMapOf<String, () -> Unit>()

    fun duringNextListing(id: String, action: () -> Unit) {
        pendingActions[id] = action
    }

    override fun isMounted(rootId: String): Boolean = mounted && super.isMounted(rootId)

    override fun query(uri: Uri, projection: Array<String>): Cursor? {
        val id = DocumentsContract.getDocumentId(uri)
        if (uri.lastPathSegment != "children") {
            check(!documentFailure) { "Injected failure" }
            val cursor = super.query(uri, projection)
            val other = otherIds[id] ?: return cursor
            return cursor?.use { replaceId(it, other) }
        }
        return when (listingFailures[id]) {
            ListingFailure.Exception -> throw IllegalStateException("Injected failure")
            ListingFailure.SecurityError -> throw SecurityException("Injected failure")
            ListingFailure.NullCursor -> null
            ListingFailure.ProviderError ->
                partial(projection) { putString(DocumentsContract.EXTRA_ERROR, "Injected") }
            ListingFailure.ProviderLoading ->
                partial(projection) { putBoolean(DocumentsContract.EXTRA_LOADING, true) }
            else -> super.query(uri, projection).also { pendingActions.remove(id)?.invoke() }
        }
    }

    private fun partial(projection: Array<String>, extra: Bundle.() -> Unit): Cursor =
        MatrixCursor(projection).also { it.extras = Bundle().apply(extra) }

    /** The document id is the first column of the projection. */
    private fun replaceId(cursor: Cursor, id: String): Cursor {
        val copy = MatrixCursor(cursor.columnNames)
        while (cursor.moveToNext()) {
            val values = Array<Any?>(cursor.columnCount) { cursor.getString(it) }
            values[0] = id
            copy.addRow(values)
        }
        return copy
    }
}
