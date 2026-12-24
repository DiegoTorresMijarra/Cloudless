package app.devicecloud.engine.platform

import app.devicecloud.engine.platform.contract.SourceCapability
import app.devicecloud.engine.platform.contract.SourceReaderContract
import app.devicecloud.engine.platform.contract.SourceReaderHarness
import app.devicecloud.engine.platform.fakes.FakeFileSystem
import app.devicecloud.engine.platform.fakes.InMemoryMediaStoreReader
import app.devicecloud.engine.platform.fakes.InMemorySourceReader
import java.time.Instant

internal class TreeHarness : SourceReaderHarness() {
    private val files = FakeFileSystem().apply {
        mount(VOLUME)
        mkdirs(VOLUME, ROOT)
    }
    private val tree = InMemorySourceReader(files)

    override val reader: SourceReader = tree
    override val source = InMemorySourceReader.folder(VOLUME, ROOT)
    override val foreignClientPath = InMemoryMediaStoreReader.CLIENT_PATH

    override val unsupported = mapOf(
        SourceCapability.PartialAccess to "partial access only exists for photos and videos",
        SourceCapability.HideFromIndex to "a folder source reads the disk, not an index",
    )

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

    override fun failListing(path: String) = files.failListing(VOLUME, "$ROOT/$path")

    override fun failProbe() {
        tree.failProbe = true
    }

    override fun documentSource(name: String, content: ByteArray): SourceRef {
        files.write(VOLUME, "Docs/$name", content, Instant.EPOCH)
        return InMemorySourceReader.document(VOLUME, "Docs/$name")
    }

    private companion object {
        const val VOLUME = "1a2b-3c4d"
        const val ROOT = "Pictures"
    }
}

internal class MediaHarness : SourceReaderHarness() {
    private val files = FakeFileSystem().apply { mount(VOLUME) }
    private val media = InMemoryMediaStoreReader(files)

    override val reader: SourceReader = media
    override val source = SourceRef(InMemoryMediaStoreReader.CLIENT_PATH)
    override val foreignClientPath = InMemorySourceReader.folder(VOLUME, "DCIM").clientPath
    override val base = "${InMemoryMediaStoreReader.PRIMARY_PREFIX}/DCIM/"

    override val unsupported = mapOf(
        SourceCapability.DocumentSource to "the media collection has no document sources",
    )

    private fun onDisk(path: String) = path.removePrefix("${InMemoryMediaStoreReader.PRIMARY_PREFIX}/")

    override fun write(path: String, content: ByteArray, mtime: Instant) =
        files.write(VOLUME, onDisk(path), content, mtime)

    override fun delete(path: String) = files.delete(VOLUME, onDisk(path))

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

    override fun failListing(path: String) = files.failListing(VOLUME, onDisk(path))

    override fun failProbe() {
        media.failProbe = true
    }

    override fun hideFromIndex(path: String) = files.hideFromIndex(VOLUME, onDisk(path))

    private companion object {
        const val VOLUME = InMemoryMediaStoreReader.PRIMARY_VOLUME
    }
}

class InMemorySourceReaderContractTest : SourceReaderContract() {
    override fun newHarness(): SourceReaderHarness = TreeHarness()
}

class InMemoryMediaStoreReaderContractTest : SourceReaderContract() {
    override fun newHarness(): SourceReaderHarness = MediaHarness()
}
