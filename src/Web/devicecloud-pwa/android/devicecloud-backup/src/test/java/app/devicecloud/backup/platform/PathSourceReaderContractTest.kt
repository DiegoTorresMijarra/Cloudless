package app.devicecloud.backup.platform

import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.SourceRef
import app.devicecloud.engine.platform.contract.ListingFailure
import app.devicecloud.engine.platform.contract.SourceCapability
import app.devicecloud.engine.platform.contract.SourceReaderContract
import app.devicecloud.engine.platform.contract.SourceReaderHarness
import java.io.File
import java.time.Instant
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

/** The contract of rule B2 over a folder of the host, with the system calls of [FakePathAccess]. */
@RunWith(RobolectricTestRunner::class)
class PathSourceReaderContractTest : SourceReaderContract() {
    override fun newHarness(): SourceReaderHarness = object : SourceReaderHarness() {
        private val world = PathWorld()
        private val access = world.access

        override val reader: SourceReader = PathSourceReader(access)
        override val source = world.source
        override val foreignClientPath = "content://com.android.externalstorage.documents/tree/primary%3ADocuments"

        override val unsupported = mapOf(
            SourceCapability.PartialAccess to "Partial access only exists for the media collection",
            SourceCapability.HideFromIndex to "A path source reads the disk, not an index",
            SourceCapability.SecondVolume to "A path source is in one volume",
            SourceCapability.PendingEntries to "Pending files are a concept of MediaStore",
            SourceCapability.DirectFileAccess to "It has no other way to read",
            SourceCapability.FailContent to "The content is read from the file itself",
            SourceCapability.DocumentSource to "A single file is tested apart: its root is the file itself",
        )

        private fun absolute(path: String) = if (path.isEmpty()) world.root.path else "${world.root.path}/$path"

        override fun write(path: String, content: ByteArray, mtime: Instant) = world.write(path, content, mtime)

        override fun delete(path: String) {
            check(world.file(path).deleteRecursively())
        }

        override fun deleteRoot() {
            check(world.root.deleteRecursively())
        }

        override fun unmountVolume() {
            access.mounted = false
        }

        override fun revokeAccess() {
            access.granted = false
        }

        override fun changeIdentity() = world.recreateRoot()

        override fun failScan(path: String, failure: ListingFailure) {
            access.failListings[absolute(path)] = failure
        }

        override fun failListing(path: String, failure: ListingFailure) = failScan(path, failure)

        override fun failProbe() {
            access.failStat = setOf(world.root.path)
        }

        override fun duringNextListing(path: String, action: () -> Unit) = access.afterNextListing(absolute(path), action)
    }
}
