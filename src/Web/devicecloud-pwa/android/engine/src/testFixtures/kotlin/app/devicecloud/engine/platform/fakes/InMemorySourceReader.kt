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
import kotlinx.coroutines.flow.emptyFlow

/** Folder and document sources over a [FakeFileSystem], like the SAF adapter. */
class InMemorySourceReader(private val files: FakeFileSystem) : SourceReader {
    var accessGranted = true
    var failProbe = false

    override val kind = SourceKind.Saf

    override fun accepts(clientPath: String): Boolean = false

    override suspend fun probe(source: SourceRef, baseline: RootIdentity?): SourceProbe = SourceProbe.Unsupported

    override fun enumerate(source: SourceRef): Flow<SourceEntry> = emptyFlow()

    override suspend fun confirmMissing(source: SourceRef, relativePath: String, probe: ProbeCache) =
        MissingCheck.Unknown

    override suspend fun openRead(source: SourceRef, relativePath: String): ReadHandle = throw IOException("skeleton")

    companion object {
        fun folder(volume: String, path: String) = SourceRef("mem-tree://$volume/$path")

        fun document(volume: String, path: String) = SourceRef("mem-doc://$volume/$path")
    }
}
