package app.devicecloud.backup.platform

import app.devicecloud.engine.platform.contract.ListingFailure
import app.devicecloud.engine.platform.contract.SourceCapability
import app.devicecloud.engine.platform.fakes.FakeFileSystem
import java.io.IOException

/** What a source of type MediaStore does not have, for the contract of `SourceReader`. */
internal val MEDIA_STORE_LACKS = mapOf(
    SourceCapability.DocumentSource to "MediaStore items are read by folder and name, not by document id.",
    SourceCapability.FailScan to "There is one query per volume: a failure makes the whole volume incomplete, never a folder.",
    SourceCapability.HiddenEntries to "The media scanner does not index hidden files.",
    SourceCapability.FailContent to "The enumeration never opens content.",
)

/**
 * MediaStore over a [FakeFileSystem]: the index is what the file system marks as indexed, one version per
 * volume, with injectable permissions and failures.
 */
internal class FakeMediaPlatform(val files: FakeFileSystem = FakeFileSystem()) : MediaPlatform {
    var access = MediaAccess.Full
    var direct = true
    var originals = true
    var failProbe = false

    /** Set on API 29, where every volume has the global version. */
    var globalVersion: String? = null

    /** Failures of the listing of a folder and everything under it, by (volume, folder). */
    val failures = mutableMapOf<Pair<String, String>, ListingFailure>()

    /** `.pending-` files are on disk; their rows are in the index under their own name. */
    val pending = mutableSetOf<Pair<String, String>>()

    /** Paths whose status cannot be read, by (volume, path). */
    val unreadableStatus = mutableSetOf<Pair<String, String>>()

    /** Rows that the next queries of media lose, as a provider that dies half way. */
    var truncatedRows = 0
    var noCursor = false

    /** Runs after the given number of rows of a media query has been read. */
    var afterRows: Pair<Int, () -> Unit>? = null

    var openCursors = 0
        private set
    var queriedRows = 0
        private set

    /** Queries that search a name in a folder, which MediaStore has no index for. */
    var nameSearches = 0
        private set
    var idLookups = 0
        private set

    override fun originalsReadable() = originals

    override fun access(): MediaAccess = access

    override fun volumes(): Set<String> {
        check(!failProbe) { "Injected probe failure" }
        return files.mountedVolumes().toSet()
    }

    override fun version(volume: String): String =
        checkNotNull(files.mediaStoreVersion(volume)) { "Volume not mounted: $volume" }
            .let { globalVersion ?: it }

    override fun directFileAccess(): Boolean = direct

    override fun media(volume: String): MediaRows? {
        if (noCursor) return null
        val root = files.find(volume, "") ?: return null
        val rows = walk(root, "").filter { it.name.substringAfterLast('.').lowercase() in MEDIA }.toList() +
            pendingRows(volume).filter { it.name.substringAfterLast('.').lowercase() in MEDIA }
        return cursor(rows)
    }

    override fun folderRows(volume: String, folder: String, name: String?): MediaRows? {
        if (name != null) nameSearches++
        when (failureOf(volume, folder)) {
            ListingFailure.NullCursor -> return null
            ListingFailure.Exception -> throw IllegalStateException("Injected query failure")
            ListingFailure.SecurityError -> throw SecurityException("Injected query failure")
            else -> Unit
        }
        val node = files.find(volume, folder)?.takeIf { it.isDirectory }
        val indexed = node?.let { walk(it, folder).filter { row -> row.folder.equals(folder, true) }.toList() }
        val rows = indexed.orEmpty() + pendingRows(volume).filter { it.folder.equals(folder, true) }
        return cursor(rows.filter { name == null || it.name.equals(name, true) })
    }

    override fun list(volume: String, folder: String): List<String>? {
        when (failureOf(volume, folder)) {
            ListingFailure.NullFileList -> return null
            ListingFailure.Exception -> throw IOException("Injected listing failure")
            ListingFailure.SecurityError -> throw SecurityException("Injected listing failure")
            else -> Unit
        }
        val node = files.find(volume, folder)?.takeIf { it.isDirectory } ?: return null
        // Android takes the names from the index: what it does not show is not listed (§4.5).
        return files.list(node).filter { it.isDirectory || it.indexed || it.name.startsWith(".pending-") }
            .map { it.name }
    }

    override fun isDirectory(volume: String, path: String): Boolean = files.find(volume, path)?.isDirectory == true

    override fun exists(volume: String, path: String): Boolean? {
        if (volume to path in unreadableStatus) return null
        return files.find(volume, path) != null
    }

    override fun row(volume: String, id: Long): MediaRows? {
        idLookups++
        val root = files.find(volume, "") ?: return null
        return cursor(walk(root, "").filter { it.id == id }.toList())
    }

    override fun open(volume: String, id: Long): OpenedMedia {
        val root = files.find(volume, "") ?: throw IOException("Volume not mounted")
        val node = nodes(root).firstOrNull { it.inode == id } ?: throw IOException("No such row")
        return OpenedMedia(node.open(), node.size)
    }

    private fun failureOf(volume: String, folder: String): ListingFailure? = failures.entries.firstOrNull { (key, _) ->
        key.first == volume && (folder == key.second || folder.startsWith("${key.second}/"))
    }?.value

    private fun pendingRows(volume: String) = pending.filter { it.first == volume }.map { (_, path) ->
        MediaRow(-1, path.substringBeforeLast('/', ""), path.substringAfterLast('/'), 0, 0, 0, pending = true)
    }

    private fun nodes(node: FakeFileSystem.Node): Sequence<FakeFileSystem.Node> = sequence {
        for (child in files.list(node)) {
            yield(child)
            if (child.isDirectory) yieldAll(nodes(child))
        }
    }

    private fun walk(folder: FakeFileSystem.Node, path: String): Sequence<MediaRow> = sequence {
        for (child in files.list(folder)) {
            if (child.isDirectory) {
                yieldAll(walk(child, if (path.isEmpty()) child.name else "$path/${child.name}"))
            } else if (child.indexed) {
                val seconds = child.mtime.epochSecond
                yield(MediaRow(child.inode, path, child.name, child.size, seconds, seconds, pending = false))
            }
        }
    }

    private fun cursor(rows: List<MediaRow>): MediaRows = object : MediaRows {
        private var read = 0
        private var closed = false

        init {
            openCursors++
        }

        override val count = rows.size

        override fun next(): MediaRow? {
            afterRows?.let { (after, action) ->
                if (read == after) {
                    afterRows = null
                    action()
                }
            }
            if (read >= rows.size - truncatedRows) return null
            queriedRows++
            return rows[read++]
        }

        override fun close() {
            if (!closed) openCursors--
            closed = true
        }
    }

    private companion object {
        val MEDIA = setOf("jpg", "jpeg", "png", "mp4")
    }
}
