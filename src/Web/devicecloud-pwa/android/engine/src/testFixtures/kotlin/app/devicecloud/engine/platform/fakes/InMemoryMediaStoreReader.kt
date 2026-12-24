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

/** The media collection over every volume of a [FakeFileSystem], with a version per volume. */
class InMemoryMediaStoreReader(private val files: FakeFileSystem) : SourceReader {
    var accessGranted = true
    var partialAccess = false
    var failProbe = false

    override val kind = SourceKind.MediaStore

    override fun accepts(clientPath: String): Boolean = false

    override suspend fun probe(source: SourceRef, baseline: RootIdentity?): SourceProbe = SourceProbe.Unsupported

    override fun enumerate(source: SourceRef): Flow<SourceEntry> = emptyFlow()

    override suspend fun confirmMissing(source: SourceRef, relativePath: String, probe: ProbeCache) =
        MissingCheck.Unknown

    override suspend fun openRead(source: SourceRef, relativePath: String): ReadHandle = throw IOException("skeleton")

    companion object {
        const val CLIENT_PATH = "content://media/external/file"
        const val PRIMARY_VOLUME = "external_primary"

        /** First segment of the relative paths of the primary volume. */
        const val PRIMARY_PREFIX = "interno"
    }
}
