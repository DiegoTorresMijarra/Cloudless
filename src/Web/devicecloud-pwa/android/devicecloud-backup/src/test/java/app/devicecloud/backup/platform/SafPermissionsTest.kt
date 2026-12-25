package app.devicecloud.backup.platform

import android.net.Uri
import android.provider.DocumentsContract
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

@RunWith(RobolectricTestRunner::class)
class SafPermissionsTest {
    private val world = SafWorld()
    private val permissions = SafPermissions(world.context)

    private fun uri(id: String): Uri = DocumentsContract.buildTreeDocumentUri(LOCAL_AUTHORITY, id)

    private fun persisted() =
        world.context.contentResolver.persistedUriPermissions.map { it.uri.toString() to it.isWritePermission }.toSet()

    @Test
    fun takeKeepsTheReadPermissionOnly() {
        permissions.take(uri("primary:DCIM"))

        assertEquals(setOf(uri("primary:DCIM").toString() to false), persisted())
    }

    @Test
    fun releaseUnusedKeepsEveryPermissionInUse() {
        listOf("primary:DCIM", "primary:Old", "$SD:Fotos").forEach { permissions.take(uri(it)) }
        val inUse = setOf(uri("primary:DCIM").toString(), uri("$SD:Fotos").toString())

        permissions.releaseUnused(inUse)

        assertEquals(inUse.map { it to false }.toSet(), persisted())
    }
}
