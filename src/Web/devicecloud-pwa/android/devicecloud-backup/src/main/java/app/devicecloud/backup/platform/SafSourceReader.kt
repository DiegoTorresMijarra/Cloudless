package app.devicecloud.backup.platform

import android.content.Context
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

/** Trees and single documents of the Storage Access Framework (app-android.md §4). */
class SafSourceReader internal constructor(private val access: DocumentsAccess) : SourceReader {
    constructor(context: Context) : this(DocumentsAccess(context))

    override val kind = SourceKind.Saf

    override fun accepts(clientPath: String): Boolean = false

    override suspend fun probe(source: SourceRef, baseline: RootIdentity?): SourceProbe = SourceProbe.NotFound

    override fun enumerate(source: SourceRef): Flow<SourceEntry> = emptyFlow()

    override suspend fun confirmMissing(
        source: SourceRef,
        folder: String,
        names: Set<String>,
        probe: ProbeCache,
    ): Map<String, MissingCheck> = names.associateWith { MissingCheck.Unknown }

    override suspend fun openRead(source: SourceRef, relativePath: String): ReadHandle =
        throw IOException("Not implemented")
}
