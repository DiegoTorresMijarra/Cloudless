package app.devicecloud.backup.platform

import app.devicecloud.engine.platform.SourceRef
import app.devicecloud.engine.platform.contract.ListingFailure
import app.devicecloud.engine.platform.contract.SourceCapability
import app.devicecloud.engine.platform.contract.SourceReaderContract
import app.devicecloud.engine.platform.contract.SourceReaderHarness
import java.time.Instant

private const val PRIMARY = "external_primary"
private const val SECOND = "1a2b-3c4d"

/** The contract of `SourceReader` with the MediaStore adapter over a simulated device. */
class MediaStoreSourceReaderContractTest : SourceReaderContract() {
    override fun newHarness(): SourceReaderHarness = object : SourceReaderHarness() {
        private val platform = FakeMediaPlatform().apply { files.mount(PRIMARY) }
        private val files get() = platform.files

        override val reader = MediaStoreSourceReader(platform)
        override val source = SourceRef(MediaStoreSourceReader.CLIENT_PATH)
        override val foreignClientPath = "content://com.android.externalstorage.documents/tree/primary%3ADCIM"
        override val base = "interno/DCIM/"
        override val secondBase = "sd-$SECOND/DCIM/"
        override val unsupported = MEDIA_STORE_LACKS

        override fun fileName(stem: String) = "$stem.jpg"

        private fun locate(path: String): Pair<String, String> {
            val first = path.substringBefore('/')
            val volume = if (first == "interno") PRIMARY else first.removePrefix("sd-")
            return volume to path.substringAfter('/', "")
        }

        override fun write(path: String, content: ByteArray, mtime: Instant) {
            val (volume, relative) = locate(path)
            files.write(volume, relative, content, mtime)
        }

        override fun delete(path: String) {
            val (volume, relative) = locate(path)
            files.delete(volume, relative)
        }

        override fun deleteRoot() = files.unmount(PRIMARY)

        override fun unmountVolume() = files.unmount(PRIMARY)

        override fun revokeAccess() {
            platform.access = MediaAccess.Denied
        }

        override fun grantPartialAccessOnly() {
            platform.access = MediaAccess.Partial
        }

        override fun changeIdentity() = files.rebuildMediaStore(PRIMARY)

        override fun failListing(path: String, failure: ListingFailure) {
            platform.failures[locate(path)] = failure
        }

        override fun mountSecondVolume() = files.mount(SECOND)

        override fun unmountSecondVolume() = files.unmount(SECOND)

        override fun changeSecondVolumeIdentity() = files.rebuildMediaStore(SECOND)

        override fun makePending(path: String) {
            val (volume, relative) = locate(path)
            files.makePending(volume, relative)
            platform.pending += volume to relative
        }

        override fun loseDirectFileAccess() {
            platform.direct = false
        }

        override fun failProbe() {
            platform.failProbe = true
        }

        override fun duringNextListing(path: String, action: () -> Unit) {
            val (volume, relative) = locate(path)
            files.duringNextListing(volume, relative, action)
        }

        override fun hideFromIndex(path: String) {
            val (volume, relative) = locate(path)
            files.hideFromIndex(volume, relative)
        }
    }
}
