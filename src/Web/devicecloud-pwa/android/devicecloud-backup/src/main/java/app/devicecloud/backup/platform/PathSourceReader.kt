package app.devicecloud.backup.platform

import android.content.Context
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
import kotlin.coroutines.cancellation.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.flow
import kotlinx.coroutines.withContext

/**
 * Folders and single files by absolute path, with all files access (app-android.md §4). The root is
 * canonicalized every time; inside it no link is followed. A folder that gives no list is never an empty
 * folder: the permission, the volume and the folder itself are checked again after every listing.
 *
 * An inode only identifies something in the internal storage: FAT and exFAT, the usual formats of a card or a
 * USB drive, may give another one in every mount (agente-pc.md §4.4).
 */
class PathSourceReader internal constructor(
    private val access: PathAccess,
    private val useRootInodeIdentity: Boolean = true,
) : SourceReader {
    constructor(context: Context) : this(PathAccess(context))

    override val kind = SourceKind.Path

    private class Root(val path: String, val stat: PathStat, val volume: String) {
        val isFile = stat.kind == PathKind.File
        val name = path.substringAfterLast('/')

        fun child(relativePath: String) = if (relativePath.isEmpty()) path else "${path.trimEnd('/')}/$relativePath"
    }

    private class Examination(val probe: SourceProbe, val root: Root? = null)

    /** [found] is what the folder was when its name was listed. */
    private class Pending(val path: String, val found: PathStat, val hidden: Boolean)

    override fun accepts(clientPath: String): Boolean = clientPath.startsWith("/")

    override suspend fun probe(source: SourceRef, baseline: RootIdentity?): SourceProbe =
        io { examine(source, baseline).probe }

    private fun examine(source: SourceRef, baseline: RootIdentity?): Examination {
        if (!accepts(source.clientPath)) return Examination(SourceProbe.Unsupported)
        if (!access.canRead()) return Examination(SourceProbe.AccessLost)
        val path = access.canonical(source.clientPath)
        if (ofAnotherUser(path)) return Examination(SourceProbe.NotFound)
        val volume = access.volume(path) ?: return Examination(SourceProbe.NotFound)
        val stat = access.stat(path)?.takeIf { it.kind == PathKind.File || it.kind == PathKind.Folder }
            ?: return Examination(SourceProbe.NotFound)
        val root = Root(path, stat, volume)
        // The type is part of the identity: a file in the place of a folder is another root in any case.
        val type = if (root.isFile) "file" else "folder"
        val inode = stat.inode.takeIf { useRootInodeIdentity && hasStableInodes(volume) }
        val identity = RootIdentity(listOfNotNull(volume, type, inode).joinToString("|"))
        val probe = if (baseline != null && baseline != identity) {
            SourceProbe.Changed(identity)
        } else {
            SourceProbe.Ok(identity)
        }
        return Examination(probe, root)
    }

    private fun hasStableInodes(volume: String) = volume == PRIMARY

    /** The shared storage of another Android user, or the folder that holds all of them. */
    private fun ofAnotherUser(path: String): Boolean {
        if (path == EMULATED) return true
        if (!path.startsWith("$EMULATED/")) return false
        return path.removePrefix("$EMULATED/").substringBefore('/') != access.userId().toString()
    }

    override fun enumerate(source: SourceRef): Flow<SourceEntry> = enumerate(source) { true }

    override fun enumerate(source: SourceRef, descend: (folder: String) -> Boolean): Flow<SourceEntry> = flow {
        // Without flowOn: a buffer would let the listing go on after the collector has seen a folder.
        val before = examineOrNull(source)
        val root = before?.root
        if (root == null || before.probe !is SourceProbe.Ok) {
            emit(unreadable(""))
            return@flow
        }
        if (root.isFile) {
            if (!isOwnFolder(root.path)) emit(file(root.name, root.stat, hidden = root.name.startsWith(".")))
        } else if (!isOwnFolder(root.path)) {
            // An explicit stack of folders still to list: no recursion and no tree in memory.
            val pending = ArrayDeque(listOf(Pending("", root.stat, hidden = false)))
            while (pending.isNotEmpty()) {
                currentCoroutineContext().ensureActive()
                val folder = pending.removeLast()
                val names = io { list(root.child(folder.path), folder.found, root.volume) }
                // What was listed after the access was lost, or the volume went away, is not the folder.
                if (io { !access.canRead() || access.volume(root.path) != root.volume }) {
                    emit(unreadable(""))
                    return@flow
                }
                if (names == null) emit(unreadable(folder.path))
                for (name in names.orEmpty()) {
                    val path = if (folder.path.isEmpty()) name else "${folder.path}/$name"
                    val full = root.child(path)
                    if (isOwnFolder(full)) continue
                    val hidden = folder.hidden || name.startsWith(".")
                    val stat = try {
                        io { access.stat(full) }
                    } catch (error: IOException) {
                        // It may be a refused folder, which must not make the scan incomplete.
                        if (descend(path)) emit(unreadable(path))
                        continue
                    }
                    when {
                        // Gone since the listing, unless the name is not the one on the disk.
                        stat == null -> if (REPLACEMENT in name) {
                            emit(SourceEntry(folder.path, null, null, type = EntryType.UndecodableName))
                        }
                        stat.kind == PathKind.Folder ->
                            if (descend(path)) pending.addLast(Pending(path, stat, hidden))
                        stat.kind == PathKind.File -> emit(file(path, stat, hidden))
                        stat.kind == PathKind.Link ->
                            emit(SourceEntry(path, null, null, hidden = hidden, type = EntryType.Symlink))
                        // Devices, sockets and FIFOs are ignored (agente-pc.md §4.6).
                    }
                }
            }
        }
        if (examineOrNull(source)?.probe != before.probe) emit(unreadable(""))
    }

    /**
     * The names in [folder], or null when it cannot be listed or it is not, before and after, the folder
     * [found] reached without any link.
     */
    private fun list(folder: String, found: PathStat, volume: String): Array<String>? = try {
        if (!isFolder(folder, found, volume)) {
            null
        } else {
            access.list(folder)?.takeIf { isFolder(folder, found, volume) }
        }
    } catch (error: CancellationException) {
        throw error
    } catch (error: Exception) {
        null
    }

    /**
     * The device tells apart what another mount puts in the same path. It is compared with what the same
     * operation found, never kept.
     */
    private fun isFolder(path: String, found: PathStat, volume: String): Boolean {
        val stat = access.stat(path) ?: return false
        if (stat.kind != PathKind.Folder || stat.device != found.device) return false
        if (hasStableInodes(volume) && stat.inode != found.inode) return false
        return access.canonical(path) == path
    }

    private suspend fun examineOrNull(source: SourceRef): Examination? = try {
        io { examine(source, null) }
    } catch (error: IOException) {
        null
    }

    private fun unreadable(path: String) = SourceEntry(path, null, null, type = EntryType.UnreadableDirectory)

    private fun file(path: String, stat: PathStat, hidden: Boolean) =
        SourceEntry(path, stat.size, stat.mtime, hidden = hidden)

    /** The folders of the app in any volume, which the engine never copies. */
    private fun isOwnFolder(path: String): Boolean = OWN_FOLDER.containsMatchIn(path)

    override suspend fun confirmMissing(
        source: SourceRef,
        folder: String,
        names: Set<String>,
        probe: ProbeCache,
    ): Map<String, MissingCheck> {
        val unknown = names.associateWith { MissingCheck.Unknown }
        val baseline = probe.baseline(source) ?: return unknown
        return try {
            val state = probe.probe(source, null) { probe(source, baseline) }
            if (state !is SourceProbe.Ok || state.identity != baseline) return unknown
            io { check(source, baseline, folder, names) } ?: unknown
        } catch (error: CancellationException) {
            throw error
        } catch (error: Exception) {
            unknown
        }
    }

    /** Null when the folder cannot be checked. */
    private fun check(
        source: SourceRef,
        baseline: RootIdentity,
        folder: String,
        names: Set<String>,
    ): Map<String, MissingCheck>? {
        val before = examine(source, baseline)
        val root = before.root?.takeIf { before.probe is SourceProbe.Ok } ?: return null
        val segments = folder.split('/').filter { it.isNotEmpty() }
        // The folder of a single file is the one that holds it, and it has nothing below.
        if (root.isFile && segments.isNotEmpty()) return null
        var path = if (root.isFile) root.path.substringBeforeLast('/') else root.path
        var found = access.stat(path) ?: return null
        var listing = list(path, found, root.volume) ?: return null
        var gone: String? = null
        for (segment in segments) {
            val matches = listing.filter { sameName(it, segment) }
            if (matches.isEmpty()) {
                gone = segment
                break
            }
            path = "$path/${matches.singleOrNull() ?: return null}"
            found = access.stat(path)?.takeIf { it.kind == PathKind.Folder } ?: return null
            listing = list(path, found, root.volume) ?: return null
        }
        val result = names.associateWith { name ->
            val matches = if (gone != null) emptyList() else listing.filter { sameName(it, name) }
            when {
                matches.isEmpty() -> MissingCheck.Missing
                matches.any { access.stat("$path/$it")?.kind == PathKind.File } -> MissingCheck.Present
                else -> MissingCheck.Unknown
            }
        }
        // Without an inode, a folder replaced while it was listed looks the same: only a name that a second
        // listing does not have either is missing.
        val again = list(path, found, root.volume) ?: return null
        if (gone != null && again.any { sameName(it, gone) }) return null
        // The listings only count if the root, and the folder that was listed, are still what they were.
        if (examine(source, baseline).probe !is SourceProbe.Ok || !isFolder(path, found, root.volume)) return null
        return result.mapValues { (name, check) ->
            val back = check == MissingCheck.Missing && again.any { sameName(it, name) }
            if (back) MissingCheck.Unknown else check
        }
    }

    override suspend fun openRead(source: SourceRef, relativePath: String): ReadHandle = io {
        val examination = examine(source, null)
        val root = examination.root ?: throw IOException("The source cannot be read: ${examination.probe}")
        val path = if (root.isFile) {
            if (relativePath != root.name) throw IOException("No such file in the source")
            root.path
        } else {
            if (relativePath.split('/').any { it.isEmpty() || it == "." || it == ".." }) {
                throw IOException("Not a path inside the source")
            }
            root.child(relativePath)
        }
        if (isOwnFolder(path)) throw IOException("The folders of the app are never read")
        val parent = path.substringBeforeLast('/')
        // O_NOFOLLOW only guards the last segment: the ones above must not be links, before and after.
        if (access.canonical(parent) != parent) throw IOException("A link leads to this file")
        val expected = access.stat(path)?.takeIf { it.kind == PathKind.File } ?: throw IOException("No such file")
        val opened = access.open(path)
        val same = opened.stat.inode == expected.inode && opened.stat.device == expected.device
        if (!same || access.canonical(parent) != parent) {
            opened.stream.close()
            throw IOException("The file changed while it was opened")
        }
        ReadHandle(opened.stream, opened.stat.size, opened.stat.mtime)
    }

    /** Runs a system call off the caller's thread; whatever it throws is an [IOException]. */
    private suspend fun <T> io(block: () -> T): T = withContext(Dispatchers.IO) {
        try {
            block()
        } catch (error: CancellationException) {
            throw error
        } catch (error: IOException) {
            throw error
        } catch (error: Exception) {
            throw IOException("The storage failed", error)
        }
    }

    private companion object {
        const val EMULATED = "/storage/emulated"

        /** How [PathAccess.volume] names the internal storage. */
        const val PRIMARY = "primary"

        /** What a byte that is not valid UTF-8 becomes when a name is decoded. */
        const val REPLACEMENT = '\uFFFD'

        val OWN_FOLDER = Regex("/Android/(data|media)/app\\.devicecloud\\.android(/|$)", RegexOption.IGNORE_CASE)
    }
}
