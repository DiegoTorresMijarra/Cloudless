package app.devicecloud.engine.platform.fakes

import app.devicecloud.engine.platform.contract.ListingFailure
import java.io.ByteArrayInputStream
import java.io.IOException
import java.io.InputStream
import java.time.Instant

/**
 * In-memory shared storage: mountable volumes with folders and files, a media index over them and
 * injectable I/O failures. Paths are `/`-separated and relative to the volume; names compare without
 * case, as on emulated and FAT storage.
 */
class FakeFileSystem {
    class Node internal constructor(val name: String, val inode: Long, val isDirectory: Boolean) {
        internal val children = mutableListOf<Node>()
        internal var content = ByteArray(0)
        internal var failContent = false
        internal var listingFailure: ListingFailure? = null
        internal var afterListing: (() -> Unit)? = null
        var mtime: Instant = Instant.EPOCH
            internal set
        var indexed = true
            internal set
        val size: Long get() = content.size.toLong()

        internal fun child(name: String) = children.firstOrNull { it.name.equals(name, ignoreCase = true) }

        fun open(): InputStream = if (failContent) {
            object : InputStream() {
                override fun read(): Int = throw IOException("Injected read failure")
            }
        } else {
            ByteArrayInputStream(content)
        }
    }

    private class Volume(var root: Node, var version: Int = 1, var mounted: Boolean = true)

    private val volumes = LinkedHashMap<String, Volume>()
    private var lastInode = 0L

    private fun newNode(name: String, directory: Boolean) = Node(name, ++lastInode, directory)

    /** Creates the volume, or mounts it again with what it had. */
    fun mount(volume: String) {
        volumes.getOrPut(volume) { Volume(newNode("", true)) }.mounted = true
    }

    fun unmount(volume: String) {
        volumes.getValue(volume).mounted = false
    }

    fun mountedVolumes(): List<String> = volumes.filterValues { it.mounted }.keys.toList()

    fun mediaStoreVersion(volume: String): String? = volumes[volume]?.takeIf { it.mounted }?.version?.toString()

    /** The file or folder at [path] (`""` is the volume root), or null when it is not there or not mounted. */
    fun find(volume: String, path: String): Node? {
        var node = volumes[volume]?.takeIf { it.mounted }?.root ?: return null
        for (segment in segments(path)) node = node.child(segment) ?: return null
        return node
    }

    /** Throws [IOException] when a failure was injected. */
    fun list(folder: Node): List<Node> {
        when (folder.listingFailure) {
            null -> Unit
            ListingFailure.SecurityError -> throw SecurityException("Injected listing failure")
            else -> throw IOException("Injected listing failure: ${folder.listingFailure}")
        }
        return folder.children.toList().also {
            val action = folder.afterListing
            folder.afterListing = null
            action?.invoke()
        }
    }

    /** Runs [action] once, between reading the next listing of the folder and returning it. */
    fun duringNextListing(volume: String, path: String, action: () -> Unit) {
        existing(volume, path).afterListing = action
    }

    fun write(volume: String, path: String, content: ByteArray, mtime: Instant) {
        val names = segments(path)
        val parent = folder(volume, names.dropLast(1))
        parent.children.removeAll { it.name.equals(names.last(), ignoreCase = true) }
        parent.children += newNode(names.last(), false).also {
            it.content = content.copyOf()
            it.mtime = mtime
        }
    }

    fun mkdirs(volume: String, path: String) {
        folder(volume, segments(path))
    }

    /** Removes a file or a folder with its content. */
    fun delete(volume: String, path: String) {
        val names = segments(path)
        var parent = volumes.getValue(volume).root
        for (segment in names.dropLast(1)) parent = parent.child(segment) ?: return
        parent.children.removeAll { it.name.equals(names.last(), ignoreCase = true) }
    }

    fun failContent(volume: String, path: String) {
        existing(volume, path).failContent = true
    }

    fun failListing(volume: String, path: String, failure: ListingFailure = ListingFailure.Exception) {
        existing(volume, path).listingFailure = failure
    }

    /** The file is renamed on disk to a `.pending-` name, and keeps its own in the index. */
    fun makePending(volume: String, path: String) {
        val old = existing(volume, path)
        val names = segments(path)
        val parent = folder(volume, names.dropLast(1))
        parent.children.remove(old)
        parent.children += newNode(".pending-1700000000-${old.name}", false).also {
            it.content = old.content
            it.mtime = old.mtime
            // The index has it as pending, so a query does not return it.
            it.indexed = false
        }
    }

    fun hideFromIndex(volume: String, path: String) {
        existing(volume, path).indexed = false
    }

    /** New MediaStore version of the volume, with an empty index and no files. */
    fun rebuildMediaStore(volume: String) {
        val target = volumes.getValue(volume)
        target.version++
        target.root = newNode("", true)
    }

    private fun existing(volume: String, path: String) =
        requireNotNull(find(volume, path)) { "No such path: $volume/$path" }

    private fun folder(volume: String, names: List<String>): Node {
        var node = volumes.getValue(volume).root
        for (name in names) {
            node = node.child(name) ?: newNode(name, true).also { node.children += it }
            require(node.isDirectory) { "$name is a file" }
        }
        return node
    }

    private fun segments(path: String) = path.split('/').filter { it.isNotEmpty() }
}
