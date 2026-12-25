package app.devicecloud.engine.platform

import java.io.Closeable
import java.io.IOException
import java.io.InputStream
import java.text.Normalizer
import java.time.Instant
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.filter

/**
 * How rule B2 compares names when it looks for a file or a parent folder: in NFC and ignoring case, as
 * the storage may keep another form of the same name.
 */
fun sameName(first: String, second: String): Boolean =
    Normalizer.normalize(first, Normalizer.Form.NFC)
        .equals(Normalizer.normalize(second, Normalizer.Form.NFC), ignoreCase = true)

/** One adapter per kind of source (app-android.md §4). */
enum class SourceKind { Saf, MediaStore, Path }

/** A source of a Job, identified by its `clientPath` exactly as stored (§4.1). */
data class SourceRef(val clientPath: String)

/**
 * Identity of the root of a source (§4.5). [root] identifies the root of a tree, a document or a
 * direct path; MediaStore has no single root and uses one identity per volume in [volumes].
 */
data class RootIdentity(val root: String? = null, val volumes: Map<String, String> = emptyMap())

sealed interface SourceProbe {
    /** The root does not exist or its volume is not mounted. */
    data object NotFound : SourceProbe

    data object AccessLost : SourceProbe

    data object Unsupported : SourceProbe

    /** The identity is not the baseline one (for MediaStore: no mounted volume of the baseline keeps it). */
    data class Changed(
        val identity: RootIdentity,
        val absentVolumes: Set<String> = emptySet(),
        val partialAccess: Boolean = false,
    ) : SourceProbe

    /**
     * [absentVolumes] and [changedVolumes] are volumes of the baseline that are not mounted or whose
     * identity changed: nothing in them may be deleted. [partialAccess] (selected photos, API 34+)
     * forbids every deletion.
     */
    data class Ok(
        val identity: RootIdentity,
        val absentVolumes: Set<String> = emptySet(),
        val changedVolumes: Set<String> = emptySet(),
        val partialAccess: Boolean = false,
    ) : SourceProbe
}

enum class EntryType {
    File,

    /** A symbolic link: listed, never followed. */
    Symlink,

    /** A folder that could not be listed (`relativePath` is `""` for the root): the scan is incomplete. */
    UnreadableDirectory,

    /**
     * A name that the platform cannot decode (not valid UTF-8): never copied (`client_invalid_name`).
     * `relativePath` is the folder that holds it (`""` for the root), never the damaged name.
     */
    UndecodableName,
}

/**
 * @property relativePath protocol path, with `/`, exact.
 * @property mtimeUtc null when the provider does not give it.
 * @property hidden the name, or the name of a folder above it, starts with `.`.
 * @property virtual a virtual document, which has no bytes to copy.
 * @property volume volume that holds the entry, when the adapter knows it.
 */
data class SourceEntry(
    val relativePath: String,
    val size: Long?,
    val mtimeUtc: Instant?,
    val hidden: Boolean = false,
    val virtual: Boolean = false,
    val volume: String? = null,
    val type: EntryType = EntryType.File,
)

/**
 * [EmptyFolder] is an [Unknown] that the user has to be told about: the folder that would prove the absence of
 * the name is listed empty, which a provider that could not read it also answers (§4.5).
 */
enum class MissingCheck { Missing, Present, Unknown, EmptyFolder }

/**
 * The baselines and the root probes of one batch of deletions: at most one probe per source and
 * volume (§4.5). Use a new instance for every batch; it is not thread safe.
 */
class ProbeCache(private val baselines: Map<SourceRef, RootIdentity>) {
    private val probes = HashMap<Pair<SourceRef, String?>, SourceProbe>()

    fun baseline(source: SourceRef): RootIdentity? = baselines[source]

    /** The cached probe of [source] and [volume], running [probe] the first time. Failures are not cached. */
    suspend fun probe(source: SourceRef, volume: String?, probe: suspend () -> SourceProbe): SourceProbe =
        probes[source to volume] ?: probe().also { probes[source to volume] = it }
}

/** An open file: its bytes, and the size and mtime it had when it was opened. */
class ReadHandle(val stream: InputStream, val size: Long, val mtimeUtc: Instant?) : Closeable {
    override fun close() = stream.close()
}

interface SourceReader {
    val kind: SourceKind

    fun accepts(clientPath: String): Boolean

    /** Storage volume that holds [relativePath]; null when the source is not split by volume. */
    fun volumeOf(relativePath: String): String? = null

    /** A single document cannot list its parent: its absence never proves a deletion (§4.5). */
    fun isSingleDocument(source: SourceRef): Boolean = false

    /** Throws [IOException] when the root cannot be examined: that is never [SourceProbe.Ok]. */
    suspend fun probe(source: SourceRef, baseline: RootIdentity?): SourceProbe

    /** Lists the files without ever reading their content. Emits nothing when the root is not accessible. */
    fun enumerate(source: SourceRef): Flow<SourceEntry>

    /**
     * Like [enumerate], without what is under a folder that [descend] refuses (`relativePath` of the
     * folder, no trailing `/`), nor the [EntryType.UnreadableDirectory] of a refused folder. The default
     * filters the full listing; adapters that walk folders override it so as not to list them.
     */
    fun enumerate(source: SourceRef, descend: (folder: String) -> Boolean): Flow<SourceEntry> =
        enumerate(source).filter { entry ->
            val path = entry.relativePath
            // These two name a folder, so the folder itself is asked about too.
            val folder = when (entry.type) {
                EntryType.UnreadableDirectory, EntryType.UndecodableName -> "$path/"
                EntryType.File, EntryType.Symlink -> path
            }
            folder.indices.none { folder[it] == '/' && !descend(folder.substring(0, it)) }
        }

    /**
     * Rule B2 (§4.5). [MissingCheck.Missing] only when a probe of this batch is `Ok` with the baseline
     * identity, the permission is still granted and the parent folder, or the nearest existing ancestor
     * up to an existing root, is listed without the name. Everything else, I/O errors included, is
     * [MissingCheck.Unknown]. Permission and listing are checked on every call. A folder source answers
     * [MissingCheck.EmptyFolder] instead of `Missing` when the listing that would prove the absence is empty.
     */
    suspend fun confirmMissing(
        source: SourceRef,
        folder: String,
        names: Set<String>,
        probe: ProbeCache,
    ): Map<String, MissingCheck>

    /** Throws [IOException] when the file cannot be opened. */
    suspend fun openRead(source: SourceRef, relativePath: String): ReadHandle
}
