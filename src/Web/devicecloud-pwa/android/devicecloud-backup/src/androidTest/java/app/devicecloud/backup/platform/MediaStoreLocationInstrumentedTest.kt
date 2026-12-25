package app.devicecloud.backup.platform

import android.Manifest
import android.content.pm.PackageManager
import android.graphics.Bitmap
import android.media.ExifInterface
import android.os.Build
import android.os.Environment
import android.os.ParcelFileDescriptor
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import app.devicecloud.engine.platform.SourceProbe
import app.devicecloud.engine.platform.SourceRef
import java.io.File
import java.io.IOException
import kotlinx.coroutines.runBlocking
import org.junit.After
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith

/** A photo with GPS data that another application owns is read as it is on disk, or not at all. */
@RunWith(AndroidJUnit4::class)
class MediaStoreLocationInstrumentedTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val context = instrumentation.targetContext
    private val folder = "Pictures/devicecloud-location-${System.nanoTime()}"
    private val directory = File(Environment.getExternalStorageDirectory(), folder)

    private fun shell(command: String) = ParcelFileDescriptor.AutoCloseInputStream(
        instrumentation.uiAutomation.executeShellCommand(command),
    ).use { it.readBytes() }

    private fun grant(permission: String) = instrumentation.uiAutomation.grantRuntimePermission(context.packageName, permission)

    @After
    fun tearDown() {
        shell("rm -rf ${directory.path}")
    }

    /** The shell copies the photo so that the test does not own it: an owner is never redacted. */
    private fun photoOfAnotherApplication(): ByteArray {
        val draft = File(context.getExternalFilesDir(null), "located.jpg")
        draft.outputStream().use { Bitmap.createBitmap(8, 8, Bitmap.Config.ARGB_8888).compress(Bitmap.CompressFormat.JPEG, 90, it) }
        ExifInterface(draft.path).apply {
            setAttribute(ExifInterface.TAG_GPS_LATITUDE, "40/1,25/1,0/1")
            setAttribute(ExifInterface.TAG_GPS_LATITUDE_REF, "N")
            setAttribute(ExifInterface.TAG_GPS_LONGITUDE, "3/1,42/1,0/1")
            setAttribute(ExifInterface.TAG_GPS_LONGITUDE_REF, "W")
            saveAttributes()
        }
        val bytes = draft.readBytes()
        val photo = File(directory, "located.jpg")
        shell("mkdir -p ${directory.path}")
        shell("cp ${draft.path} ${photo.path}")
        scanVisibleMedia(context, photo)
        draft.delete()
        return bytes
    }

    private fun probe() = runBlocking {
        MediaStoreSourceReader(AndroidMediaPlatform(context))
            .probe(SourceRef(MediaStoreSourceReader.CLIENT_PATH), null)
    }

    private fun read() = runBlocking {
        MediaStoreSourceReader(AndroidMediaPlatform(context))
            .openRead(SourceRef(MediaStoreSourceReader.CLIENT_PATH), "interno/$folder/located.jpg")
            .use { it.stream.readBytes() }
    }

    @Test
    fun theLocationOfAPhotoIsReadOrTheFileIsRefused() {
        if (Build.VERSION.SDK_INT >= 33) {
            grant(Manifest.permission.READ_MEDIA_IMAGES)
            grant(Manifest.permission.READ_MEDIA_VIDEO)
        } else {
            grant(Manifest.permission.READ_EXTERNAL_STORAGE)
        }
        val original = photoOfAnotherApplication()

        // Since API 34 the access to all files already lifts the redaction.
        val allFiles = Build.VERSION.SDK_INT >= 34 && Environment.isExternalStorageManager()
        val granted = context.checkSelfPermission(Manifest.permission.ACCESS_MEDIA_LOCATION) == PackageManager.PERMISSION_GRANTED
        if (!granted && !allFiles) {
            assertEquals(SourceProbe.AccessLost, probe())
            assertTrue(runCatching { read() }.exceptionOrNull() is IOException)
        }

        grant(Manifest.permission.ACCESS_MEDIA_LOCATION)

        assertTrue(probe() is SourceProbe.Ok)
        assertArrayEquals(original, read())
    }
}
