package app.devicecloud.engine.platform.fakes

import app.devicecloud.engine.platform.EntryType
import app.devicecloud.engine.platform.MissingCheck
import app.devicecloud.engine.platform.ReadHandle
import app.devicecloud.engine.platform.SourceEntry
import app.devicecloud.engine.platform.sameName
import java.io.FileNotFoundException
import java.io.IOException
import kotlinx.coroutines.flow.FlowCollector

/** The whole source is incomplete: no access, or no root to list. */
internal suspend fun FlowCollector<SourceEntry>.unreadableRoot(volume: String) {
    emit(SourceEntry("", null, null, false, volume = volume, type = EntryType.UnreadableDirectory))
}

/**
 * Walks [folder], emitting its files; [prefix] is `""` or ends in `/`. Returns false when [granted]
 * stops being true: what a source without permission lists as empty must not look like a full scan.
 */
internal suspend fun FlowCollector<SourceEntry>.walk(
    files: FakeFileSystem,
    folder: FakeFileSystem.Node,
    prefix: String,
    volume: String,
    hidden: Boolean,
    granted: () -> Boolean,
    descend: (String) -> Boolean = { true },
    include: (FakeFileSystem.Node) -> Boolean,
): Boolean {
    val children = try {
        files.list(folder)
    } catch (_: IOException) {
        null
    } catch (_: SecurityException) {
        null
    }
    if (!granted()) {
        unreadableRoot(volume)
        return false
    }
    if (children == null) {
        emit(SourceEntry(prefix.removeSuffix("/"), null, null, hidden, volume = volume, type = EntryType.UnreadableDirectory))
        return true
    }
    for (child in children) {
        val childHidden = hidden || child.name.startsWith(".")
        if (child.isDirectory) {
            val path = "$prefix${child.name}"
            if (descend(path) && !walk(files, child, "$path/", volume, childHidden, granted, descend, include)) return false
        } else if (include(child)) {
            emit(SourceEntry(prefix + child.name, child.size, child.mtime, childHidden, volume = volume))
            if (!granted()) {
                unreadableRoot(volume)
                return false
            }
        }
    }
    return true
}

private val pendingName = Regex("""\.pending-\d+-(.+)""")

/**
 * Third condition of rule B2, for the [names] of one folder: `Missing` only when that folder, or the
 * nearest existing ancestor up to [root], is listed without the next segment. A folder that cannot be
 * listed gives `Unknown`, and one listed empty gives [emptyListing]. The folder is listed once for all its names.
 */
internal fun FakeFileSystem.lookUp(
    root: FakeFileSystem.Node,
    folders: List<String>,
    names: Set<String>,
    emptyListing: MissingCheck = MissingCheck.Missing,
): Map<String, MissingCheck> {
    fun all(check: MissingCheck) = names.associateWith { check }
    fun listed(folder: FakeFileSystem.Node) = try {
        list(folder)
    } catch (_: IOException) {
        null
    } catch (_: SecurityException) {
        null
    }

    var folder = root
    for (name in folders) {
        val children = listed(folder) ?: return all(MissingCheck.Unknown)
        val matches = children.filter { sameName(it.name, name) }
        if (matches.isEmpty()) return all(if (children.isEmpty()) emptyListing else MissingCheck.Missing)
        folder = matches.singleOrNull()?.takeIf { it.isDirectory } ?: return all(MissingCheck.Unknown)
    }
    val children = listed(folder) ?: return all(MissingCheck.Unknown)
    if (children.isEmpty()) return all(emptyListing)
    return names.associateWith { name ->
        val matches = children.filter { sameName(it.name, name) }
        when {
            matches.any { !it.isDirectory } -> MissingCheck.Present
            matches.isNotEmpty() -> MissingCheck.Unknown
            // A file being written is on disk under another name.
            children.any { child ->
                pendingName.matchEntire(child.name)?.let { sameName(it.groupValues[1], name) } == true
            } -> MissingCheck.Unknown
            else -> MissingCheck.Missing
        }
    }
}

internal fun openFile(node: FakeFileSystem.Node?, relativePath: String): ReadHandle {
    if (node == null || node.isDirectory) throw FileNotFoundException(relativePath)
    return ReadHandle(node.open(), node.size, node.mtime)
}
