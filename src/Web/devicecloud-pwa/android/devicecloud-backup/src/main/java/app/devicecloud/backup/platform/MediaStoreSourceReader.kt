package app.devicecloud.backup.platform

import app.devicecloud.engine.platform.MissingCheck
import app.devicecloud.engine.platform.ProbeCache
import app.devicecloud.engine.platform.ReadHandle
import app.devicecloud.engine.platform.RootIdentity
import app.devicecloud.engine.platform.SourceEntry
import app.devicecloud.engine.platform.SourceKind
import app.devicecloud.engine.platform.SourceProbe
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.SourceRef
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.emptyFlow

class MediaStoreSourceReader internal constructor(private val platform: MediaPlatform) : SourceReader {
    override val kind = SourceKind.MediaStore

    override fun accepts(clientPath: String): Boolean = false

    override suspend fun probe(source: SourceRef, baseline: RootIdentity?): SourceProbe = SourceProbe.Unsupported

    override fun enumerate(source: SourceRef): Flow<SourceEntry> = emptyFlow()

    override suspend fun confirmMissing(
        source: SourceRef,
        folder: String,
        names: Set<String>,
        probe: ProbeCache,
    ): Map<String, MissingCheck> = names.associateWith { MissingCheck.Present }

    override suspend fun openRead(source: SourceRef, relativePath: String): ReadHandle =
        ReadHandle(ByteArray(0).inputStream(), 0, null)

    companion object {
        const val CLIENT_PATH = "content://media/external/file"
    }
}
