package app.devicecloud.backup.platform

import android.content.Context
import android.media.MediaScannerConnection
import android.net.Uri
import android.provider.MediaStore
import java.io.File
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull

/**
 * Scans [file] and fails, saying why, unless the media scanner indexed it and this application can see it
 * in MediaStore: what comes afterwards is then about the reader and not about the device.
 */
internal fun scanVisibleMedia(context: Context, file: File) {
    // MediaProvider ignores the media permissions of an application that targets less than API 33 (on a
    // device of API 33 or higher): it has to be what the app targets.
    assertEquals("The test APK must target what the app targets", 36, context.applicationInfo.targetSdkVersion)
    var indexed: Uri? = null
    val done = CountDownLatch(1)
    MediaScannerConnection.scanFile(context, arrayOf(file.path), null) { _, uri ->
        indexed = uri
        done.countDown()
    }
    check(done.await(30, TimeUnit.SECONDS)) { "The media scanner did not answer" }
    val uri = indexed
    assertNotNull("The media scanner did not index ${file.path}", uri)
    val rows = context.contentResolver.query(uri!!, arrayOf(MediaStore.MediaColumns.DISPLAY_NAME), null, null, null)
    val names = rows?.use { generateSequence { if (it.moveToNext()) it.getString(0) else null }.toList() }
    assertEquals("$uri is indexed, but this application does not see it", listOf(file.name), names)
}
