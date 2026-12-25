package app.devicecloud.backup.platform

import androidx.test.ext.junit.runners.AndroidJUnit4
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.contract.ListingFailure
import app.devicecloud.engine.platform.contract.SourceCapability
import app.devicecloud.engine.platform.contract.SourceReaderContract
import app.devicecloud.engine.platform.contract.SourceReaderHarness
import java.io.File
import java.time.Instant
import org.junit.runner.RunWith

/** The contract over the real shared storage, with all files access given by `appops`. */
@RunWith(AndroidJUnit4::class)
class PathSourceReaderInstrumentedContractTest : SourceReaderContract() {
    override fun newHarness(): SourceReaderHarness = object : SourceReaderHarness() {
        private val access: FaultyPathAccess

        init {
            PathDevice.emptyRoot()
            access = FaultyPathAccess(PathDevice.context)
        }

        override val reader: SourceReader = PathSourceReader(access)
        override val source = PathDevice.source
        override val foreignClientPath = "content://media/external/file"

        override val unsupported = mapOf(
            SourceCapability.PartialAccess to "Partial access only exists for the media collection",
            SourceCapability.HideFromIndex to "A path source reads the disk, not an index",
            SourceCapability.SecondVolume to "A path source is in one volume",
            SourceCapability.PendingEntries to "Pending files are a concept of MediaStore",
            SourceCapability.DirectFileAccess to "It has no other way to read",
            SourceCapability.FailContent to "The content is read from the file itself",
            SourceCapability.DocumentSource to "A single file is tested apart: its root is the file itself",
        )

        private fun file(path: String) = if (path.isEmpty()) PathDevice.root else File(PathDevice.root, path)

        override fun write(path: String, content: ByteArray, mtime: Instant) {
            file(path).takeIf { it.isDirectory }?.deleteRecursively()
            SafDevice.write(file(path), content, mtime)
        }

        override fun delete(path: String) {
            check(file(path).deleteRecursively())
        }

        override fun deleteRoot() {
            check(PathDevice.root.deleteRecursively())
        }

        // Taking the real permission back would kill the process, and the primary volume stays.
        override fun unmountVolume() {
            access.mounted = false
        }

        override fun revokeAccess() {
            access.granted = false
        }

        override fun changeIdentity() = PathDevice.recreateRoot()

        override fun failScan(path: String, failure: ListingFailure) {
            access.failListings[file(path).path] = failure
        }

        override fun failListing(path: String, failure: ListingFailure) = failScan(path, failure)

        override fun failProbe() {
            access.failStat = PathDevice.root.path
        }

        override fun duringNextListing(path: String, action: () -> Unit) =
            access.duringNextListing(file(path).path, action)
    }
}
