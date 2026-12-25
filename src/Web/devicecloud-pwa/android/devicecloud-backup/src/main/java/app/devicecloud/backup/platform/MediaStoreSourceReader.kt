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
import java.text.Normalizer
import java.time.Instant
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.FlowCollector
import kotlinx.coroutines.flow.flow
import kotlinx.coroutines.withContext

private const val PRIMARY_VOLUME = "external_primary"
private const val PRIMARY_PREFIX = "interno"
private const val CARD_PREFIX = "sd-"
private const val REMEMBERED_ITEMS = 200_000
private val PENDING_NAME = Regex("""\.pending-\d+-(.+)""")

/**
 * Camera and gallery: the images and videos of MediaStore, volume by volume (app-android.md §4). Paths are
 * `interno/<RELATIVE_PATH><DISPLAY_NAME>` or `sd-<volume>/…`. Whatever cannot be checked makes the
 * enumeration incomplete or a deletion `Unknown`.
 *
 * Items in the trash of the gallery are not listed, so they count as deleted once rule B2 holds; items
 * still being written (`IS_PENDING`) are left for the next run.
 */
class MediaStoreSourceReader internal constructor(
    private val platform: MediaPlatform,
    private val rememberedItems: Int = REMEMBERED_ITEMS,
) : SourceReader {
    constructor(context: Context) : this(AndroidMediaPlatform(context))

    /**
     * Ids of the items seen, by volume and path, so that opening one does not search the collection by name,
     * which has no index. The least recently used ones are dropped; a dropped one is searched by name.
     */
    private val remembered = object : LinkedHashMap<String, Long>(16, 0.75f, true) {
        override fun removeEldestEntry(eldest: MutableMap.MutableEntry<String, Long>) = size > rememberedItems
    }

    override val kind = SourceKind.MediaStore

    override fun accepts(clientPath: String): Boolean = clientPath == CLIENT_PATH

    override fun volumeOf(relativePath: String): String? = volumeOfPrefix(relativePath.substringBefore('/'))

    override suspend fun probe(source: SourceRef, baseline: RootIdentity?): SourceProbe = withContext(Dispatchers.IO) {
        if (!accepts(source.clientPath)) return@withContext SourceProbe.Unsupported
        try {
            examine(baseline)
        } catch (_: SecurityException) {
            SourceProbe.AccessLost
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (failure: Exception) {
            throw IOException("MediaStore cannot be examined", failure)
        }
    }

    private fun examine(baseline: RootIdentity?): SourceProbe {
        val access = platform.access()
        // Without the originals no file of another application can be read: the source waits for the permission as a
        // whole, instead of failing file by file.
        if (access == MediaAccess.Denied || !platform.originalsReadable()) return SourceProbe.AccessLost
        val identity = RootIdentity(volumes = platform.volumes().associateWith(platform::version))
        if (identity.volumes.isEmpty()) return SourceProbe.NotFound
        val known = baseline?.volumes.orEmpty()
        val absent = known.keys - identity.volumes.keys
        val changed = known.filter { (volume, version) -> volume !in absent && identity.volumes[volume] != version }.keys
        val partial = access == MediaAccess.Partial
        return when {
            changed.isNotEmpty() && absent.size + changed.size == known.size ->
                SourceProbe.Changed(identity, absent, partial)

            else -> SourceProbe.Ok(identity, absent, changed, partial)
        }
    }

    // Not moved to another dispatcher here: a buffer would let the listing run ahead of the collector.
    override fun enumerate(source: SourceRef): Flow<SourceEntry> = flow {
        val access = attempt { platform.access() }
        val volumes = attempt { platform.volumes() }
        val originals = attempt { platform.originalsReadable() } == true
        if (access == null || access == MediaAccess.Denied || !originals || volumes.isNullOrEmpty()) {
            emit(unreadable(null))
            return@flow
        }
        for (volume in volumes.sortedBy { it != PRIMARY_VOLUME }) {
            if (!listVolume(volume, access)) {
                emit(unreadable(volume))
                return@flow
            }
        }
        if (attempt { platform.volumes() } != volumes) emit(unreadable(null))
    }

    /** Emits the files of the volume; false if the listing cannot be taken as complete. */
    private suspend fun FlowCollector<SourceEntry>.listVolume(volume: String, access: MediaAccess): Boolean {
        val version = attempt { platform.version(volume) } ?: return false
        val rows = attempt { platform.media(volume) } ?: return false
        return rows.use {
            var read = 0
            while (true) {
                val row = attempt { rows.next() } ?: break
                read++
                if (row.pending) continue
                remember(volume, row)
                emit(entry(volume, row))
            }
            // Access, volume and MediaStore database must still be those the listing started with.
            attempt {
                read == rows.count && platform.access() == access && platform.originalsReadable() &&
                    volume in platform.volumes() &&
                    platform.version(volume) == version
            } == true
        }
    }

    private fun entry(volume: String, row: MediaRow) = SourceEntry(
        relativePath = join(prefixOf(volume), join(row.folder, row.name)),
        size = row.size,
        mtimeUtc = row.mtime(),
        volume = volume,
    )

    private fun unreadable(volume: String?) =
        SourceEntry("", null, null, volume = volume, type = EntryType.UnreadableDirectory)

    override suspend fun confirmMissing(
        source: SourceRef,
        folder: String,
        names: Set<String>,
        probe: ProbeCache,
    ): Map<String, MissingCheck> = withContext(Dispatchers.IO) {
        val checked = attempt { check(source, folder, names, probe) }
        checked ?: names.associateWith { MissingCheck.Unknown }
    }

    /** Rule B2; null when one of its conditions does not hold. */
    private suspend fun check(
        source: SourceRef,
        folder: String,
        names: Set<String>,
        cache: ProbeCache,
    ): Map<String, MissingCheck>? {
        if (!accepts(source.clientPath) || folder.isEmpty()) return null
        val baseline = cache.baseline(source) ?: return null
        val volume = volumeOfPrefix(folder.substringBefore('/')) ?: return null
        val expected = baseline.volumes[volume] ?: return null
        val relative = folder.substringAfter('/', "")

        val probed = cache.probe(source, volume) { probe(source, baseline) }
        if (probed !is SourceProbe.Ok || probed.partialAccess) return null
        if (volume in probed.absentVolumes || volume in probed.changedVolumes) return null

        // The probe is cached for the batch: what it says is checked again around the listing.
        fun stillHolds() = platform.access() == MediaAccess.Full && platform.originalsReadable() &&
            platform.directFileAccess() && volume in platform.volumes() && platform.version(volume) == expected
        if (!stillHolds()) return null
        val indexed = platform.folderRows(volume, relative)?.use { rows ->
            generateSequence(rows::next).toList().takeIf { it.size == rows.count }
        } ?: return null
        val listed = lookUp(volume, relative, names) ?: return null
        // Since API 30 a listing only shows what the index shows: before a Missing, the exact path is asked for.
        val onDisk = listed.mapValues { (name, result) ->
            if (result == MissingCheck.Missing) statusOf(volume, join(relative, name)) else result
        }
        if (!stillHolds()) return null

        return onDisk.mapValues { (name, result) ->
            // Still in the index although it is not on disk: MediaStore and the disk disagree.
            val disagrees = result == MissingCheck.Missing && indexed.any { sameName(it.name, name) }
            if (disagrees) MissingCheck.Unknown else result
        }
    }

    /** What the disk says about [names] in [folder], walking down from the root of the volume. */
    private fun lookUp(volume: String, folder: String, names: Set<String>): Map<String, MissingCheck>? {
        var current = ""
        for (segment in folder.split('/').filter(String::isNotEmpty)) {
            val children = platform.list(volume, current) ?: return null
            val matches = children.filter { sameName(it, segment) }
            // The nearest existing ancestor does not have the next folder: the files are gone with it.
            if (matches.isEmpty()) return names.associateWith { MissingCheck.Missing }
            val path = join(current, matches.singleOrNull() ?: return null)
            if (!platform.isDirectory(volume, path)) return null
            current = path
        }
        val children = platform.list(volume, current) ?: return null
        return names.associateWith { name ->
            val same = children.filter { sameName(it, name) }
            when {
                same.any { !platform.isDirectory(volume, join(current, it)) } -> MissingCheck.Present
                same.isNotEmpty() -> MissingCheck.Unknown
                children.any { isPendingFileOf(it, name) } -> MissingCheck.Unknown
                else -> MissingCheck.Missing
            }
        }
    }

    /** Missing only if the file system says that no form of the name is there. */
    private fun statusOf(volume: String, path: String): MissingCheck {
        val answers = setOf(
            path,
            Normalizer.normalize(path, Normalizer.Form.NFC),
            Normalizer.normalize(path, Normalizer.Form.NFD),
        ).map { platform.exists(volume, it) }
        return when {
            true in answers -> MissingCheck.Present
            null in answers -> MissingCheck.Unknown
            else -> MissingCheck.Missing
        }
    }

    private fun isPendingFileOf(child: String, name: String) =
        PENDING_NAME.matchEntire(child)?.let { sameName(it.groupValues[1], name) } == true

    override suspend fun openRead(source: SourceRef, relativePath: String): ReadHandle = withContext(Dispatchers.IO) {
        try {
            open(relativePath)
        } catch (failure: IOException) {
            throw failure
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (failure: Exception) {
            throw IOException("Cannot open a media item", failure)
        }
    }

    private fun open(relativePath: String): ReadHandle {
        val volume = volumeOfPrefix(relativePath.substringBefore('/')) ?: throw IOException("Not a media path")
        val path = relativePath.substringAfter('/', "")
        val folder = path.substringBeforeLast('/', "")
        val name = path.substringAfterLast('/')
        val row = rememberedRow(volume, folder, name) ?: searchRow(volume, folder, name)
        val opened = platform.open(volume, row.id)
        return ReadHandle(opened.stream, opened.size ?: row.size ?: 0, row.mtime())
    }

    /** The row of the remembered id, only if it is still the item of that exact path. */
    private fun rememberedRow(volume: String, folder: String, name: String): MediaRow? {
        val id = synchronized(remembered) { remembered[key(volume, folder, name)] } ?: return null
        val rows = platform.row(volume, id) ?: return null
        val row = rows.use { rows.next() } ?: return null
        return row.takeIf { !it.pending && it.folder == folder && it.name == name }
    }

    private fun searchRow(volume: String, folder: String, name: String): MediaRow {
        val rows = platform.folderRows(volume, folder, name) ?: throw IOException("MediaStore gave no listing")
        val files = rows.use { generateSequence(rows::next).filterNot { it.pending }.toList() }
        val row = files.firstOrNull { it.name == name } ?: files.firstOrNull { sameName(it.name, name) }
            ?: throw IOException("No such media item")
        if (row.folder == folder && row.name == name) remember(volume, row)
        return row
    }

    private fun remember(volume: String, row: MediaRow) {
        synchronized(remembered) { remembered[key(volume, row.folder, row.name)] = row.id }
    }

    private fun key(volume: String, folder: String, name: String) = "$volume/${join(folder, name)}"

    private fun MediaRow.mtime() = (dateModified?.takeIf { it > 0 } ?: dateAdded)?.let(Instant::ofEpochSecond)

    private fun prefixOf(volume: String) = if (volume == PRIMARY_VOLUME) PRIMARY_PREFIX else CARD_PREFIX + volume

    private fun volumeOfPrefix(prefix: String) = when {
        prefix == PRIMARY_PREFIX -> PRIMARY_VOLUME
        prefix.startsWith(CARD_PREFIX) -> prefix.removePrefix(CARD_PREFIX)
        else -> null
    }

    private fun join(folder: String, name: String) =
        if (folder.isEmpty()) name else if (name.isEmpty()) folder else "$folder/$name"

    /** null when [block] fails: the caller reports what it could not check. */
    private inline fun <T> attempt(block: () -> T): T? = try {
        block()
    } catch (cancelled: CancellationException) {
        throw cancelled
    } catch (_: Exception) {
        null
    }

    companion object {
        const val CLIENT_PATH = "content://media/external/file"
    }
}
