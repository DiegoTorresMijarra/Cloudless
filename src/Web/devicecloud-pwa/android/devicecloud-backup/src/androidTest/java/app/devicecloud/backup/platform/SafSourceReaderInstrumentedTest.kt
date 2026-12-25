package app.devicecloud.backup.platform

import android.net.Uri
import android.provider.DocumentsContract
import androidx.test.ext.junit.runners.AndroidJUnit4
import app.devicecloud.engine.platform.MissingCheck
import app.devicecloud.engine.platform.ProbeCache
import app.devicecloud.engine.platform.RootIdentity
import app.devicecloud.engine.platform.SourceProbe
import app.devicecloud.engine.platform.SourceRef
import java.io.File
import java.time.Instant
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assume.assumeTrue
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class SafSourceReaderInstrumentedTest {
    private val context = SafDevice.context

    @Test
    fun releaseUnusedKeepsThePermissionsOfTheSources() {
        SafDevice.emptyRoot()
        SafDevice.write(File(SafDevice.root, "a.txt"), "a".toByteArray(), Instant.parse("2026-03-04T05:06:07Z"))
        val tree = SafDevice.tree()
        val document = SafDevice.document("a.txt")
        val reader = SafSourceReader(context)

        SafPermissions(context).releaseUnused(setOf(tree.clientPath))

        assertEquals(
            listOf(tree.clientPath),
            context.contentResolver.persistedUriPermissions.map { it.uri.toString() },
        )
        runBlocking {
            assertEquals(SourceProbe.AccessLost, reader.probe(document, null))
            val id = DocumentsContract.getTreeDocumentId(Uri.parse(tree.clientPath))
            assertEquals(
                SourceProbe.Ok(RootIdentity("${SafDevice.AUTHORITY}|$id")),
                reader.probe(tree, null),
            )
        }
    }

    /**
     * A removable card, as a virtual disk of the emulator. The ids of the provider have the UUID of the
     * volume, so this is what checks them against the real volumes: ejected, and replaced by another one.
     */
    @Test
    fun anEjectedCardIsNotFoundAndAnotherOneDoesNotTakeItsPlace() {
        SafDevice.shell("sm set-virtual-disk true")
        try {
            val disk = runCatching {
                SafDevice.await("a virtual disk") { SafDevice.shell("sm list-disks").trim().lines().firstOrNull { it.startsWith("disk:") } }
            }.getOrNull()
            assumeTrue("This device cannot create a virtual disk", disk != null)
            val card = publicVolume(checkNotNull(disk))
            val source = SafDevice.cardTree(card.uuid)
            // The permission is not what is tested here: there is none to take on a card that goes away.
            val access = object : DocumentsAccess(context) {
                override fun canRead(uri: String) = true
            }
            val reader = SafSourceReader(access)
            val baseline = RootIdentity("${SafDevice.AUTHORITY}|${card.uuid}:DCIM")
            SafDevice.await("the card in the storage manager") { true.takeIf { access.isMounted(card.uuid) } }

            SafDevice.shell("sm unmount ${card.id}")
            SafDevice.await("the card to go away") { true.takeIf { !access.isMounted(card.uuid) } }

            assertNotFound(reader, source, baseline)

            val other = publicVolume(disk)
            SafDevice.await("the other card") { true.takeIf { access.isMounted(other.uuid) } }

            assertNotFound(reader, source, baseline)
        } finally {
            SafDevice.shell("sm set-virtual-disk false")
        }
    }

    private fun assertNotFound(reader: SafSourceReader, source: SourceRef, baseline: RootIdentity) = runBlocking {
        assertEquals(SourceProbe.NotFound, reader.probe(source, baseline))
        val check = reader.confirmMissing(source, "", setOf("a"), ProbeCache(mapOf(source to baseline)))
        assertEquals(mapOf("a" to MissingCheck.Unknown), check)
    }

    private class Volume(val id: String, val uuid: String)

    /** Formats [disk] as a public volume, which gets a new UUID, and waits until it is mounted. */
    private fun publicVolume(disk: String): Volume {
        val before = publicVolumes().map { it.uuid }.toSet()
        SafDevice.shell("sm partition $disk public")
        return SafDevice.await("a new public volume") { publicVolumes().firstOrNull { it.uuid !in before } }
    }

    /** Lines of `sm list-volumes public`: `public:7,1 mounted 1A2B-3C4D`. */
    private fun publicVolumes(): List<Volume> = SafDevice.shell("sm list-volumes public").lines()
        .map { it.trim().split(' ') }
        .filter { it.size == 3 && it[1] == "mounted" }
        .map { Volume(it[0], it[2]) }
}
