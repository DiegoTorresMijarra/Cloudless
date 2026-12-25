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
import java.io.IOException
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.flow

/** The media collection over every volume of a [FakeFileSystem], with a version per volume. */
class InMemoryMediaStoreReader(private val files: FakeFileSystem) : SourceReader {
    var accessGranted = true
    var partialAccess = false
    var failProbe = false
    var directFileAccess = true

    override val kind = SourceKind.MediaStore

    override fun accepts(clientPath: String): Boolean = clientPath == CLIENT_PATH

    override fun volumeOf(relativePath: String): String = volumeOfPrefix(relativePath.substringBefore('/'))

    override suspend fun probe(source: SourceRef, baseline: RootIdentity?): SourceProbe {
        if (failProbe) throw IOException("Injected probe failure")
        if (!accepts(source.clientPath)) return SourceProbe.Unsupported
        if (!accessGranted) return SourceProbe.AccessLost
        val identity = RootIdentity(
            volumes = files.mountedVolumes().associateWith { files.mediaStoreVersion(it)!! },
        )
        val known = baseline?.volumes.orEmpty()
        val absent = known.keys - identity.volumes.keys
        val changed = (known.keys - absent).filter { known[it] != identity.volumes[it] }.toSet()
        return when {
            known.isNotEmpty() && absent.size == known.size -> SourceProbe.NotFound
            known.isNotEmpty() && absent.size + changed.size == known.size ->
                SourceProbe.Changed(identity, absent, partialAccess)
            else -> SourceProbe.Ok(identity, absent, changed, partialAccess)
        }
    }

    override fun enumerate(source: SourceRef): Flow<SourceEntry> = flow {
        if (!accepts(source.clientPath)) return@flow
        if (!accessGranted) {
            unreadableRoot(PRIMARY_VOLUME)
            return@flow
        }
        for (volume in files.mountedVolumes()) {
            val root = files.find(volume, "")!!
            val complete = walk(files, root, "${prefix(volume)}/", volume, hidden = false, { accessGranted }) {
                it.indexed
            }
            if (!complete) break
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
        if (fresh !is SourceProbe.Ok || fresh.partialAccess || partialAccess || !accessGranted) return unknown
        // Without reading by path the disk cannot confirm what the index says (API 29 without legacy).
        if (!directFileAccess || folder.isEmpty()) return unknown
        val segments = folder.split('/')
        val volume = volumeOfPrefix(segments.first())
        val version = baseline.volumes[volume] ?: return unknown
        if (volume in fresh.absentVolumes || volume in fresh.changedVolumes) return unknown
        if (files.mediaStoreVersion(volume) != version) return unknown
        // The disk, not only the index, must confirm it.
        val root = files.find(volume, "") ?: return unknown
        val result = files.lookUp(root, segments.drop(1), names)
        // What was listed only counts if the permission and the volume are still there afterwards.
        val stillThere = accessGranted && !partialAccess && files.mediaStoreVersion(volume) == version
        return if (stillThere) result else unknown
    }

    override suspend fun openRead(source: SourceRef, relativePath: String): ReadHandle {
        if (!accessGranted) throw IOException("Access lost")
        val volume = volumeOf(relativePath)
        val node = files.find(volume, relativePath.substringAfter('/', ""))?.takeIf { it.indexed }
        return openFile(node, relativePath)
    }

    private fun prefix(volume: String) = if (volume == PRIMARY_VOLUME) PRIMARY_PREFIX else "sd-$volume"

    private fun volumeOfPrefix(prefix: String) =
        if (prefix == PRIMARY_PREFIX) PRIMARY_VOLUME else prefix.removePrefix("sd-")

    companion object {
        const val CLIENT_PATH = "content://media/external/file"
        const val PRIMARY_VOLUME = "external_primary"

        /** First segment of the relative paths of the primary volume. */
        const val PRIMARY_PREFIX = "interno"
    }
}
