package app.devicecloud.engine.platform.fakes

import app.devicecloud.engine.platform.EntryType
import app.devicecloud.engine.platform.MissingCheck
import app.devicecloud.engine.platform.ReadHandle
import app.devicecloud.engine.platform.SourceEntry
import java.io.FileNotFoundException
import java.io.IOException
import kotlinx.coroutines.flow.FlowCollector

/** Walks [folder], emitting its files; [prefix] is `""` or ends in `/`. */
internal suspend fun FlowCollector<SourceEntry>.walk(
    files: FakeFileSystem,
    folder: FakeFileSystem.Node,
    prefix: String,
    volume: String,
    hidden: Boolean,
    include: (FakeFileSystem.Node) -> Boolean,
) {
    val children = try {
        files.list(folder)
    } catch (_: IOException) {
        emit(SourceEntry(prefix.removeSuffix("/"), null, null, hidden, volume = volume, type = EntryType.UnreadableDirectory))
        return
    }
    for (child in children) {
        val childHidden = hidden || child.name.startsWith(".")
        if (child.isDirectory) {
            walk(files, child, "$prefix${child.name}/", volume, childHidden, include)
        } else if (include(child)) {
            emit(SourceEntry(prefix + child.name, child.size, child.mtime, childHidden, volume = volume))
        }
    }
}

/**
 * Third condition of rule B2: `Missing` only when the parent, or the nearest existing ancestor up to
 * [root], is listed without the next segment. A folder that cannot be listed gives `Unknown`.
 */
internal fun FakeFileSystem.lookUp(root: FakeFileSystem.Node, segments: List<String>): MissingCheck {
    var folder = root
    for ((position, name) in segments.withIndex()) {
        val children = try {
            list(folder)
        } catch (_: IOException) {
            return MissingCheck.Unknown
        }
        val child = children.firstOrNull { it.name.equals(name, ignoreCase = true) } ?: return MissingCheck.Missing
        val last = position == segments.lastIndex
        if (child.isDirectory == last) return MissingCheck.Unknown
        folder = child
    }
    return MissingCheck.Present
}

internal fun openFile(node: FakeFileSystem.Node?, relativePath: String): ReadHandle {
    if (node == null || node.isDirectory) throw FileNotFoundException(relativePath)
    return ReadHandle(node.open(), node.size, node.mtime)
}
