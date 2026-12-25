package app.devicecloud.backup.platform

import android.content.Intent
import android.net.Uri
import android.provider.DocumentsContract
import androidx.test.ext.junit.runners.AndroidJUnit4
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.SourceRef
import app.devicecloud.engine.platform.contract.ListingFailure
import app.devicecloud.engine.platform.contract.SourceCapability
import app.devicecloud.engine.platform.contract.SourceReaderContract
import app.devicecloud.engine.platform.contract.SourceReaderHarness
import java.io.File
import java.time.Instant
import org.junit.BeforeClass
import org.junit.runner.RunWith

/** The contract against the real local storage provider, with a tree chosen in the real picker. */
@RunWith(AndroidJUnit4::class)
class SafSourceReaderInstrumentedContractTest : SourceReaderContract() {
    companion object {
        /** The folder is chosen once: every test finds its permission kept, and a picker that fails, fails once. */
        @BeforeClass
        @JvmStatic
        fun chooseTheFolder() {
            SafDevice.emptyRoot()
            SafDevice.tree()
        }
    }

    override fun newHarness(): SourceReaderHarness = object : SourceReaderHarness() {
        private val root: String
        private val access: FaultyDocumentsAccess
        private var documentFile: File? = null

        override val source: SourceRef

        init {
            SafDevice.emptyRoot()
            source = SafDevice.tree()
            root = DocumentsContract.getTreeDocumentId(Uri.parse(source.clientPath))
            access = FaultyDocumentsAccess(SafDevice.context)
        }

        override val reader: SourceReader = SafSourceReader(access)
        override val foreignClientPath = "content://media/external/file"

        override val unsupported = mapOf(
            SourceCapability.PartialAccess to "SAF permissions are all or nothing",
            SourceCapability.HideFromIndex to "SAF lists the disk, not an index",
            SourceCapability.SecondVolume to "A tree is in one volume",
            SourceCapability.PendingEntries to "SAF has no pending documents",
            SourceCapability.DirectFileAccess to "SAF reads only through the provider",
            SourceCapability.FailContent to "Listing and content are separate calls, covered by the unit tests",
        )

        private fun file(path: String) = if (path.isEmpty()) SafDevice.root else File(SafDevice.root, path)

        private fun id(path: String) = if (path.isEmpty()) root else "$root/$path"

        override fun write(path: String, content: ByteArray, mtime: Instant) {
            // A file that turns into a folder, or the reverse, is replaced.
            file(path).takeIf { it.isDirectory }?.deleteRecursively()
            SafDevice.write(file(path), content, mtime)
        }

        override fun delete(path: String) {
            file(path).deleteRecursively()
        }

        override fun deleteRoot() {
            SafDevice.root.deleteRecursively()
        }

        override fun unmountVolume() {
            access.mounted = false
        }

        override fun revokeAccess() {
            SafDevice.context.contentResolver
                .releasePersistableUriPermission(Uri.parse(source.clientPath), Intent.FLAG_GRANT_READ_URI_PERMISSION)
        }

        // The ids of the local provider are paths: another identity can only be simulated.
        override fun changeIdentity() {
            SafDevice.root.listFiles()?.forEach { it.deleteRecursively() }
            access.otherIds[root] = "primary:Other"
        }

        override fun failScan(path: String, failure: ListingFailure) {
            access.listingFailures[id(path)] = failure
        }

        override fun failListing(path: String, failure: ListingFailure) = failScan(path, failure)

        override fun failProbe() {
            access.documentFailure = true
        }

        override fun duringNextListing(path: String, action: () -> Unit) = access.duringNextListing(id(path), action)

        override fun documentSource(name: String, content: ByteArray): SourceRef {
            val file = file(name)
            SafDevice.write(file, content, Instant.parse("2026-03-04T05:06:07Z"))
            documentFile = file
            return SafDevice.document(name)
        }

        override fun deleteDocument() {
            checkNotNull(documentFile).delete()
        }
    }
}
