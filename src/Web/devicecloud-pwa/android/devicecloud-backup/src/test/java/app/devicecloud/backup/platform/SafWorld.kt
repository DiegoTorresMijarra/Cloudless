package app.devicecloud.backup.platform

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Environment
import android.os.Process
import android.os.storage.StorageManager
import android.provider.DocumentsContract
import androidx.test.core.app.ApplicationProvider
import app.devicecloud.engine.platform.SourceRef
import java.io.File
import java.nio.file.Files
import java.time.Instant
import org.robolectric.Robolectric
import org.robolectric.Shadows.shadowOf
import org.robolectric.shadows.StorageVolumeBuilder

internal const val LOCAL_AUTHORITY = "com.android.externalstorage.documents"
internal const val SD = "1A2B-3C4D"

/** Storage volumes, the local provider and the persisted permissions of one Robolectric test. */
internal class SafWorld {
    val context: Context = ApplicationProvider.getApplicationContext()
    val provider: FakeStorageProvider =
        Robolectric.buildContentProvider(FakeStorageProvider::class.java).create(LOCAL_AUTHORITY).get()
    private val folders = mapOf("primary" to newFolder(), SD to newFolder())

    init {
        mount("primary", SD)
    }

    private fun newFolder(): File = Files.createTempDirectory("saf").toFile().apply { deleteOnExit() }

    /** Exactly [ids] are mounted afterwards. */
    fun mount(vararg ids: String) {
        val storage = shadowOf(context.getSystemService(StorageManager::class.java))
        storage.resetStorageVolumeList()
        provider.volumes.clear()
        for (id in ids) {
            val folder = folders[id] ?: newFolder()
            provider.volumes[id] = folder
            val primary = id == "primary"
            storage.addStorageVolume(
                StorageVolumeBuilder(id, folder, "SD card", Process.myUserHandle(), Environment.MEDIA_MOUNTED)
                    .setIsPrimary(primary)
                    .setIsRemovable(!primary)
                    .setFsUuid(if (primary) null else id)
                    .build(),
            )
        }
    }

    fun write(id: String, content: String = id.substringAfterLast('/'), mtime: Instant = MTIME) =
        write(id, content.toByteArray(), mtime)

    fun write(id: String, content: ByteArray, mtime: Instant) {
        val file = provider.file(id)
        file.parentFile!!.mkdirs()
        file.writeBytes(content)
        check(file.setLastModified(mtime.toEpochMilli()))
    }

    fun delete(id: String) {
        check(provider.file(id).deleteRecursively())
    }

    fun tree(rootId: String, authority: String = LOCAL_AUTHORITY): SourceRef {
        provider.file(rootId).mkdirs()
        return grant(DocumentsContract.buildTreeDocumentUri(authority, rootId))
    }

    fun document(id: String, authority: String = LOCAL_AUTHORITY): SourceRef =
        grant(DocumentsContract.buildDocumentUri(authority, id))

    private fun grant(uri: Uri): SourceRef {
        context.contentResolver.takePersistableUriPermission(uri, Intent.FLAG_GRANT_READ_URI_PERMISSION)
        return SourceRef(uri.toString())
    }

    fun revoke(source: SourceRef) {
        context.contentResolver.releasePersistableUriPermission(
            Uri.parse(source.clientPath),
            Intent.FLAG_GRANT_READ_URI_PERMISSION,
        )
    }

    companion object {
        val MTIME: Instant = Instant.parse("2026-03-04T05:06:07Z")
    }
}
