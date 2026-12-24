package app.devicecloud.engine.platform

import app.devicecloud.engine.platform.contract.ListingFailure
import app.devicecloud.engine.platform.contract.SourceCapability
import app.devicecloud.engine.platform.contract.SourceReaderContract
import app.devicecloud.engine.platform.contract.SourceReaderHarness
import app.devicecloud.engine.platform.fakes.FakeFileSystem
import app.devicecloud.engine.platform.fakes.InMemoryMediaStoreReader
import app.devicecloud.engine.platform.fakes.InMemorySourceReader
import java.time.Instant

/** [wrap] puts a defective reader in front of the double, for the detection tests. */
internal class TreeHarness(
    wrap: (SourceReader, FakeFileSystem) -> SourceReader = { reader, _ -> reader },
    skipped: Set<SourceCapability> = emptySet(),
) : SourceReaderHarness() {
    private val files = FakeFileSystem().apply {
        mount(VOLUME)
        mkdirs(VOLUME, ROOT)
    }
    private val tree = InMemorySourceReader(files)

    override val reader: SourceReader = wrap(tree, files)
    override val source = InMemorySourceReader.folder(VOLUME, ROOT)
    override val foreignClientPath = InMemoryMediaStoreReader.CLIENT_PATH

    override val unsupported = mapOf(
        SourceCapability.PartialAccess to "partial access only exists for photos and videos",
        SourceCapability.HideFromIndex to "a folder source reads the disk, not an index",
        SourceCapability.SecondVolume to "a folder source is in one volume",
        SourceCapability.PendingEntries to "only the media index has pending files",
        SourceCapability.DirectFileAccess to "a folder source is read through its provider",
    ) + skipped.associateWith { "skipped by a defective harness" }

    override fun write(path: String, content: ByteArray, mtime: Instant) =
        files.write(VOLUME, "$ROOT/$path", content, mtime)

    override fun delete(path: String) = files.delete(VOLUME, "$ROOT/$path")

    override fun deleteRoot() = files.delete(VOLUME, ROOT)

    override fun unmountVolume() = files.unmount(VOLUME)

    override fun revokeAccess() {
        tree.accessGranted = false
    }

    override fun changeIdentity() {
        files.delete(VOLUME, ROOT)
        files.mkdirs(VOLUME, ROOT)
    }

    override fun failContent(path: String) = files.failContent(VOLUME, "$ROOT/$path")

    override fun failScan(path: String, failure: ListingFailure) = failListing(path, failure)

    override fun failListing(path: String, failure: ListingFailure) =
        files.failListing(VOLUME, "$ROOT/$path", failure)

    override fun deleteDocument() = files.delete(VOLUME, documentPath!!)

    override fun duringNextListing(path: String, action: () -> Unit) =
        files.duringNextListing(VOLUME, "$ROOT/$path", action)

    private var documentPath: String? = null

    override fun failProbe() {
        tree.failProbe = true
    }

    override fun documentSource(name: String, content: ByteArray): SourceRef {
        documentPath = "Docs/$name"
        files.write(VOLUME, "Docs/$name", content, Instant.EPOCH)
        return InMemorySourceReader.document(VOLUME, "Docs/$name")
    }

    private companion object {
        const val VOLUME = "1a2b-3c4d"
        const val ROOT = "Pictures"
    }
}

internal class MediaHarness(
    wrap: (SourceReader, FakeFileSystem) -> SourceReader = { reader, _ -> reader },
) : SourceReaderHarness() {
    private val files = FakeFileSystem().apply { mount(VOLUME) }
    private val media = InMemoryMediaStoreReader(files)

    override val reader: SourceReader = wrap(media, files)
    override val source = SourceRef(InMemoryMediaStoreReader.CLIENT_PATH)
    override val foreignClientPath = InMemorySourceReader.folder(VOLUME, "DCIM").clientPath
    override val base = "${InMemoryMediaStoreReader.PRIMARY_PREFIX}/DCIM/"

    override val unsupported = mapOf(
        SourceCapability.DocumentSource to "the media collection has no document sources",
        SourceCapability.HiddenEntries to "the media index has no hidden files",
    )

    override fun fileName(stem: String) = "$stem.jpg"

    override val secondBase = "sd-$SECOND/DCIM/"

    private fun volume(path: String) = if (path.startsWith("sd-$SECOND/")) SECOND else VOLUME

    private fun onDisk(path: String) =
        path.removePrefix("${InMemoryMediaStoreReader.PRIMARY_PREFIX}/").removePrefix("sd-$SECOND/")

    override fun write(path: String, content: ByteArray, mtime: Instant) =
        files.write(volume(path), onDisk(path), content, mtime)

    override fun delete(path: String) = files.delete(volume(path), onDisk(path))

    override fun deleteRoot() = files.unmount(VOLUME)

    override fun unmountVolume() = files.unmount(VOLUME)

    override fun revokeAccess() {
        media.accessGranted = false
    }

    override fun grantPartialAccessOnly() {
        media.partialAccess = true
    }

    override fun changeIdentity() = files.rebuildMediaStore(VOLUME)

    override fun failContent(path: String) = files.failContent(VOLUME, onDisk(path))

    override fun failScan(path: String, failure: ListingFailure) = failListing(path, failure)

    override fun failListing(path: String, failure: ListingFailure) =
        files.failListing(volume(path), onDisk(path), failure)

    override fun mountSecondVolume() = files.mount(SECOND)

    override fun unmountSecondVolume() = files.unmount(SECOND)

    override fun changeSecondVolumeIdentity() = files.rebuildMediaStore(SECOND)

    override fun makePending(path: String) = files.makePending(volume(path), onDisk(path))

    override fun duringNextListing(path: String, action: () -> Unit) =
        files.duringNextListing(volume(path), onDisk(path), action)

    override fun loseDirectFileAccess() {
        media.directFileAccess = false
    }

    override fun failProbe() {
        media.failProbe = true
    }

    override fun hideFromIndex(path: String) = files.hideFromIndex(VOLUME, onDisk(path))

    private companion object {
        const val VOLUME = InMemoryMediaStoreReader.PRIMARY_VOLUME
        const val SECOND = "1a2b-3c4d"
    }
}

class InMemorySourceReaderContractTest : SourceReaderContract() {
    override fun newHarness(): SourceReaderHarness = TreeHarness()
}

class InMemoryMediaStoreReaderContractTest : SourceReaderContract() {
    override fun newHarness(): SourceReaderHarness = MediaHarness()
}
