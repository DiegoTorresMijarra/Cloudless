package app.devicecloud.backup.platform

import android.content.Context
import android.net.Uri
import android.os.ParcelFileDescriptor
import android.provider.DocumentsContract
import android.provider.DocumentsContract.Document
import app.devicecloud.engine.platform.EntryType
import app.devicecloud.engine.platform.MissingCheck
import app.devicecloud.engine.platform.ProbeCache
import app.devicecloud.engine.platform.ReadHandle
import app.devicecloud.engine.platform.RootIdentity
import app.devicecloud.engine.platform.SourceEntry
import app.devicecloud.engine.platform.SourceKind
import app.devicecloud.engine.platform.SourceProbe
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.SourceRef
import app.devicecloud.engine.platform.sameName
import java.io.IOException
import java.time.Instant
import kotlin.coroutines.cancellation.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.flow
import kotlinx.coroutines.withContext

/**
 * Trees and single documents of the Storage Access Framework (app-android.md §4). Only the provider of
 * the local storage is read: any other one is [SourceProbe.Unsupported] and receives no query. A cursor
 * that is null, has an error or is still loading is never a listing.
 */
class SafSourceReader internal constructor(private val access: DocumentsAccess) : SourceReader {
    constructor(context: Context) : this(DocumentsAccess(context))

    override val kind = SourceKind.Saf

    /** The last folder that [openRead] listed, so that the files of one folder list it once. */
    @Volatile
    private var lastFolder: Folder? = null

    private class Folder(val source: SourceRef, val path: String, val children: Map<String, String>)

    private class Target(val clientPath: String, val uri: Uri, val documentId: String, val isTree: Boolean) {
        val isLocal = uri.authority == LOCAL_AUTHORITY

        /** The volume prefix of the ids of the local provider, `<volume>:<path>`. */
        val volume = documentId.substringBefore(':')

        fun document(id: String): Uri =
            if (isTree) DocumentsContract.buildDocumentUriUsingTree(uri, id) else uri

        fun children(id: String): Uri = DocumentsContract.buildChildDocumentsUriUsingTree(uri, id)
    }

    private class Row(
        val id: String,
        val name: String,
        val isDirectory: Boolean,
        val size: Long?,
        val mtime: Instant?,
        val virtual: Boolean,
    )

    private class Examination(val probe: SourceProbe, val root: Row? = null)

    private fun parse(clientPath: String): Target? {
        val uri = Uri.parse(clientPath)
        val segments = uri.pathSegments
        if (uri.scheme != "content" || segments.size != 2) return null
        val isTree = segments[0] == "tree"
        if (!isTree && segments[0] != "document") return null
        return Target(clientPath, uri, segments[1], isTree)
    }

    override fun accepts(clientPath: String): Boolean = parse(clientPath) != null

    override fun isSingleDocument(source: SourceRef): Boolean = parse(source.clientPath)?.isTree == false

    override suspend fun probe(source: SourceRef, baseline: RootIdentity?): SourceProbe =
        io { examine(parse(source.clientPath), baseline).probe }

    /** Whether the source can be read at all, without any query. */
    private fun closedReason(target: Target?): SourceProbe? = when {
        target == null || !target.isLocal -> SourceProbe.Unsupported
        !access.isMounted(target.volume) -> SourceProbe.NotFound
        !access.canRead(target.clientPath) -> SourceProbe.AccessLost
        else -> null
    }

    private fun examine(target: Target?, baseline: RootIdentity?): Examination {
        closedReason(target)?.let { return Examination(it) }
        checkNotNull(target)
        val root = try {
            read(target.document(target.documentId))?.firstOrNull()
        } catch (error: SecurityException) {
            return Examination(SourceProbe.AccessLost)
        }
        // A tree whose root is now a file, or the reverse, is not the root that was chosen.
        if (root == null || root.isDirectory != target.isTree) return Examination(SourceProbe.NotFound)
        val identity = RootIdentity("$LOCAL_AUTHORITY|${root.id}")
        val probe = if (baseline != null && baseline != identity) {
            SourceProbe.Changed(identity)
        } else {
            SourceProbe.Ok(identity)
        }
        return Examination(probe, root)
    }

    /** Null when the provider gives no cursor; throws when what it gives is not a whole answer. */
    private fun read(uri: Uri): List<Row>? = access.query(uri, PROJECTION)?.use { cursor ->
        val extras = cursor.extras
        if (extras.getBoolean(DocumentsContract.EXTRA_LOADING) || extras.containsKey(DocumentsContract.EXTRA_ERROR)) {
            throw IOException("The provider gave a partial answer")
        }
        buildList {
            while (cursor.moveToNext()) {
                val id = cursor.getString(0)
                val name = cursor.getString(1)
                if (id == null || name == null || name.isEmpty() || name == "." || name == ".." || '/' in name) {
                    throw IOException("The provider gave a document without a usable name")
                }
                val flags = if (cursor.isNull(5)) 0 else cursor.getInt(5)
                add(
                    Row(
                        id = id,
                        name = name,
                        isDirectory = cursor.getString(2) == Document.MIME_TYPE_DIR,
                        size = if (cursor.isNull(3)) null else cursor.getLong(3),
                        mtime = if (cursor.isNull(4)) null else cursor.getLong(4).takeIf { it > 0 }?.let(Instant::ofEpochMilli),
                        virtual = flags and Document.FLAG_VIRTUAL_DOCUMENT != 0,
                    ),
                )
            }
        }
    }

    /** The children of the folder [id], or null when it cannot be listed whole. */
    private fun list(target: Target, id: String): List<Row>? = try {
        read(target.children(id))
    } catch (error: CancellationException) {
        throw error
    } catch (error: Exception) {
        null
    }

    override fun enumerate(source: SourceRef): Flow<SourceEntry> = enumerate(source) { true }

    override fun enumerate(source: SourceRef, descend: (folder: String) -> Boolean): Flow<SourceEntry> = flow {
        // Without flowOn: a buffer would let the listing go on after the collector has seen a folder.
        val target = parse(source.clientPath)
        val before = examineOrNull(target)
        val root = before?.root
        if (target == null || root == null || before.probe !is SourceProbe.Ok) {
            emit(unreadable(""))
            return@flow
        }
        if (!target.isTree) {
            emit(entry(root.name, root, hidden = root.name.startsWith(".")))
        } else {
            // An explicit stack of folders still to list: no recursion and no tree in memory.
            val pending = ArrayDeque(listOf(Pending("", target.documentId, hidden = false)))
            while (pending.isNotEmpty()) {
                currentCoroutineContext().ensureActive()
                val folder = pending.removeLast()
                val children = io { list(target, folder.id) }
                if (children == null) emit(unreadable(folder.path))
                for (child in children.orEmpty()) {
                    val path = if (folder.path.isEmpty()) child.name else "${folder.path}/${child.name}"
                    val hidden = folder.hidden || child.name.startsWith(".")
                    if (!child.isDirectory) {
                        emit(entry(path, child, hidden))
                    } else if (descend(path)) {
                        pending.addLast(Pending(path, child.id, hidden))
                    }
                }
                // What was listed after the access was lost, or the volume went away, is not the tree.
                if (io { closedReason(target) } != null) {
                    emit(unreadable(""))
                    return@flow
                }
            }
        }
        val after = examineOrNull(target)?.probe
        if (after != before.probe) emit(unreadable(""))
    }

    private class Pending(val path: String, val id: String, val hidden: Boolean)

    private suspend fun examineOrNull(target: Target?): Examination? = try {
        io { examine(target, null) }
    } catch (error: IOException) {
        null
    }

    private fun unreadable(path: String) = SourceEntry(path, null, null, type = EntryType.UnreadableDirectory)

    private fun entry(path: String, row: Row, hidden: Boolean) =
        SourceEntry(path, row.size, row.mtime, hidden = hidden, virtual = row.virtual)

    override suspend fun confirmMissing(
        source: SourceRef,
        folder: String,
        names: Set<String>,
        probe: ProbeCache,
    ): Map<String, MissingCheck> {
        val unknown = names.associateWith { MissingCheck.Unknown }
        // A single document has no folder to list: its absence is never confirmed.
        val target = parse(source.clientPath)?.takeIf { it.isTree } ?: return unknown
        val baseline = probe.baseline(source) ?: return unknown
        return try {
            val state = probe.probe(source, null) { probe(source, baseline) }
            if (state !is SourceProbe.Ok || state.identity != baseline) return unknown
            io { check(target, baseline, folder, names) } ?: unknown
        } catch (error: CancellationException) {
            throw error
        } catch (error: Exception) {
            unknown
        }
    }

    /** Null when the folder cannot be checked. */
    private fun check(target: Target, baseline: RootIdentity, folder: String, names: Set<String>): Map<String, MissingCheck>? {
        if (examine(target, baseline).probe !is SourceProbe.Ok) return null
        var id = target.documentId
        var listing = list(target, id) ?: return null
        var folderIsGone = false
        for (segment in folder.split('/').filter { it.isNotEmpty() }) {
            val matches = listing.filter { sameName(it.name, segment) }
            if (matches.isEmpty()) {
                folderIsGone = true
                break
            }
            id = matches.singleOrNull()?.takeIf { it.isDirectory }?.id ?: return null
            listing = list(target, id) ?: return null
        }
        // The local provider answers a folder it could not read with an empty listing and no error, so an
        // empty listing is no evidence that anything is gone.
        val empty = listing.isEmpty()
        val result = names.associateWith { name ->
            if (empty) return@associateWith MissingCheck.EmptyFolder
            val matches = if (folderIsGone) emptyList() else listing.filter { sameName(it.name, name) }
            when {
                matches.isEmpty() -> MissingCheck.Missing
                matches.any { !it.isDirectory } -> MissingCheck.Present
                else -> MissingCheck.Unknown
            }
        }
        // The listing only counts if the root, and the folder that was listed, are still what they were.
        if (examine(target, baseline).probe !is SourceProbe.Ok) return null
        if (id != target.documentId && read(target.document(id))?.singleOrNull()?.isDirectory != true) return null
        return result
    }

    override suspend fun openRead(source: SourceRef, relativePath: String): ReadHandle = io {
        val target = parse(source.clientPath)
        closedReason(target)?.let { throw IOException("The source cannot be read: $it") }
        checkNotNull(target)
        val file = if (target.isTree) {
            find(source, target, relativePath)
        } else {
            read(target.document(target.documentId))?.singleOrNull()?.takeIf { it.name == relativePath }
        }
        if (file == null || file.isDirectory) throw IOException("No such file in the source")
        if (file.virtual) throw IOException("A virtual document has no content")
        val descriptor = access.openDescriptor(target.document(file.id)) ?: throw IOException("The provider did not open the file")
        val size = descriptor.statSize.takeIf { it >= 0 } ?: file.size
        if (size == null) {
            descriptor.close()
            throw IOException("The size of the file is unknown")
        }
        ReadHandle(ParcelFileDescriptor.AutoCloseInputStream(descriptor), size, file.mtime)
    }

    /** The file of a tree at [relativePath], with names compared exactly. */
    private fun find(source: SourceRef, target: Target, relativePath: String): Row? {
        val path = relativePath.substringBeforeLast('/', "")
        val name = relativePath.substringAfterLast('/')
        val cached = lastFolder?.takeIf { it.source == source && it.path == path }?.children?.get(name)
        if (cached != null) {
            read(target.document(cached))?.singleOrNull()?.takeIf { it.name == name }?.let { return it }
        }
        var id = target.documentId
        for (segment in path.split('/').filter { it.isNotEmpty() }) {
            id = list(target, id)?.singleOrNull { it.name == segment && it.isDirectory }?.id ?: return null
        }
        val children = list(target, id) ?: return null
        lastFolder = Folder(source, path, children.associate { it.name to it.id })
        return children.singleOrNull { it.name == name }
    }

    /** Runs a provider call off the caller's thread; whatever it throws is an [IOException]. */
    private suspend fun <T> io(block: () -> T): T = withContext(Dispatchers.IO) {
        try {
            block()
        } catch (error: CancellationException) {
            throw error
        } catch (error: IOException) {
            throw error
        } catch (error: Exception) {
            throw IOException("The provider failed", error)
        }
    }

    private companion object {
        const val LOCAL_AUTHORITY = "com.android.externalstorage.documents"

        val PROJECTION = arrayOf(
            Document.COLUMN_DOCUMENT_ID,
            Document.COLUMN_DISPLAY_NAME,
            Document.COLUMN_MIME_TYPE,
            Document.COLUMN_SIZE,
            Document.COLUMN_LAST_MODIFIED,
            Document.COLUMN_FLAGS,
        )
    }
}
