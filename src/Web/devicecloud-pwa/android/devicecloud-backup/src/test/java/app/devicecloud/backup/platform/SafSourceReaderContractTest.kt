package app.devicecloud.backup.platform

import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.SourceRef
import app.devicecloud.engine.platform.contract.ListingFailure
import app.devicecloud.engine.platform.contract.SourceCapability
import app.devicecloud.engine.platform.contract.SourceReaderContract
import app.devicecloud.engine.platform.contract.SourceReaderHarness
import java.time.Instant
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

@RunWith(RobolectricTestRunner::class)
class SafSourceReaderContractTest : SourceReaderContract() {
    override fun newHarness(): SourceReaderHarness = object : SourceReaderHarness() {
        private val world = SafWorld()
        private val root = "primary:Contract"
        private var documentId = ""

        override val reader: SourceReader = SafSourceReader(world.context)
        override val source = world.tree(root)
        override val foreignClientPath = "content://media/external/file"

        override val unsupported = mapOf(
            SourceCapability.PartialAccess to "SAF permissions are all or nothing",
            SourceCapability.HideFromIndex to "SAF lists the disk, not an index",
            SourceCapability.SecondVolume to "A tree is in one volume",
            SourceCapability.PendingEntries to "SAF has no pending documents",
            SourceCapability.DirectFileAccess to "SAF reads only through the provider",
            SourceCapability.FailContent to "Listing and content are separate calls, covered by the unit tests",
        )

        private fun id(path: String) = if (path.isEmpty()) root else "$root/$path"

        override fun write(path: String, content: ByteArray, mtime: Instant) {
            // A file that turns into a folder, or the reverse, is replaced.
            world.provider.file(id(path)).takeIf { it.isDirectory }?.deleteRecursively()
            world.write(id(path), content, mtime)
        }

        override fun delete(path: String) = world.delete(id(path))

        override fun deleteRoot() = world.delete(root)

        override fun unmountVolume() = world.mount(SD)

        override fun revokeAccess() = world.revoke(source)

        override fun changeIdentity() {
            world.provider.file(root).listFiles()?.forEach { it.deleteRecursively() }
            world.provider.otherIds[root] = "primary:Other"
        }

        override fun failScan(path: String, failure: ListingFailure) {
            world.provider.listingFailures[id(path)] = failure
        }

        override fun failListing(path: String, failure: ListingFailure) = failScan(path, failure)

        override fun failProbe() {
            world.provider.documentFailure = { IllegalStateException("Injected failure") }
        }

        override fun duringNextListing(path: String, action: () -> Unit) =
            world.provider.duringNextListing(id(path), action)

        override fun documentSource(name: String, content: ByteArray): SourceRef {
            documentId = "primary:Documents/$name"
            world.write(documentId, content, SafWorld.MTIME)
            return world.document(documentId)
        }

        override fun deleteDocument() = world.delete(documentId)
    }
}
