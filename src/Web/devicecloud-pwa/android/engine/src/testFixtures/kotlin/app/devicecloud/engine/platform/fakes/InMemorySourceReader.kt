package app.devicecloud.engine.platform.fakes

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
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.flow

/** Folder and document sources over a [FakeFileSystem], like the SAF adapter. */
class InMemorySourceReader(private val files: FakeFileSystem) : SourceReader {
    var accessGranted = true
    var failProbe = false

    override val kind = SourceKind.Saf

    override fun accepts(clientPath: String): Boolean =
        clientPath.startsWith(TREE) || clientPath.startsWith(DOCUMENT)

    override fun isSingleDocument(source: SourceRef): Boolean = source.clientPath.startsWith(DOCUMENT)

    override suspend fun probe(source: SourceRef, baseline: RootIdentity?): SourceProbe {
        if (failProbe) throw IOException("Injected probe failure")
        val location = locate(source) ?: return SourceProbe.Unsupported
        if (location.volume !in files.mountedVolumes()) return SourceProbe.NotFound
        if (!accessGranted) return SourceProbe.AccessLost
        val root = root(location) ?: return SourceProbe.NotFound
        val identity = identityOf(location, root)
        return if (baseline != null && baseline != identity) SourceProbe.Changed(identity) else SourceProbe.Ok(identity)
    }

    override fun enumerate(source: SourceRef): Flow<SourceEntry> = enumerate(source) { true }

    override fun enumerate(source: SourceRef, descend: (folder: String) -> Boolean): Flow<SourceEntry> = flow {
        val location = locate(source) ?: return@flow
        val root = root(location).takeIf { accessGranted }
        if (root == null) {
            unreadableRoot(location.volume)
        } else if (location.document) {
            emit(SourceEntry(root.name, root.size, root.mtime, root.name.startsWith("."), volume = location.volume))
        } else {
            walk(files, root, "", location.volume, hidden = false, { accessGranted }, descend) { true }
        }
    }

    override suspend fun confirmMissing(
        source: SourceRef,
        folder: String,
        names: Set<String>,
        probe: ProbeCache,
    ): Map<String, MissingCheck> {
        val unknown = names.associateWith { MissingCheck.Unknown }
        val baseline = probe.baseline(source) ?: return unknown
        val fresh = try {
            probe.probe(source, null) { probe(source, baseline) }
        } catch (_: IOException) {
            return unknown
        }
        if (fresh !is SourceProbe.Ok || !accessGranted) return unknown
        val location = locate(source) ?: return unknown
        val root = root(location) ?: return unknown
        // The probe is one per batch: the root that is there now must still be the one of the baseline.
        if (identityOf(location, root) != baseline) return unknown
        // A document cannot list its parent: its absence proves nothing.
        if (location.document) {
            return names.associateWith {
                if (folder.isEmpty() && sameName(it, root.name)) MissingCheck.Present else MissingCheck.Unknown
            }
        }
        val segments = folder.split('/').filter { it.isNotEmpty() }
        val result = files.lookUp(root, segments, names, emptyListing = MissingCheck.EmptyFolder)
        // What was listed only counts if the permission and the root are still there afterwards.
        val stillThere = accessGranted && root(location)?.let { identityOf(location, it) } == baseline
        return if (stillThere) result else unknown
    }

    override suspend fun openRead(source: SourceRef, relativePath: String): ReadHandle {
        if (!accessGranted) throw IOException("Access lost")
        val location = locate(source) ?: throw IOException("Unsupported source")
        val path = if (location.document) location.path else "${location.path}/$relativePath"
        return openFile(files.find(location.volume, path), relativePath)
    }

    private data class Location(val document: Boolean, val volume: String, val path: String)

    private fun locate(source: SourceRef): Location? {
        if (!accepts(source.clientPath)) return null
        val document = source.clientPath.startsWith(DOCUMENT)
        val rest = source.clientPath.removePrefix(if (document) DOCUMENT else TREE)
        return Location(document, rest.substringBefore('/'), rest.substringAfter('/', ""))
    }

    private fun identityOf(location: Location, root: FakeFileSystem.Node) =
        RootIdentity("${location.volume}:${root.inode}")

    private fun root(location: Location) =
        files.find(location.volume, location.path)?.takeIf { it.isDirectory != location.document }

    companion object {
        private const val TREE = "mem-tree://"
        private const val DOCUMENT = "mem-doc://"

        fun folder(volume: String, path: String) = SourceRef("$TREE$volume/$path")

        fun document(volume: String, path: String) = SourceRef("$DOCUMENT$volume/$path")
    }
}
