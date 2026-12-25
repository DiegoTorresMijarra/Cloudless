package app.devicecloud.backup.platform

import android.Manifest
import android.media.MediaScannerConnection
import android.os.Build
import android.os.Environment
import android.os.ParcelFileDescriptor
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import app.devicecloud.engine.platform.MissingCheck
import app.devicecloud.engine.platform.ProbeCache
import app.devicecloud.engine.platform.SourceProbe
import app.devicecloud.engine.platform.SourceRef
import java.io.File
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assume.assumeTrue
import org.junit.Test
import org.junit.runner.RunWith

/**
 * MediaStore as a user has it, with the media permissions and without all files access: since API 30 a
 * listing by path only shows what the index shows, so a `.nomedia` file must not look like a deletion.
 *
 * Its name sorts first on purpose: other tests give the test app all files access, and taking it away kills
 * the process.
 */
@RunWith(AndroidJUnit4::class)
class AllFilesAccessAbsentMediaStoreInstrumentedTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val context = instrumentation.targetContext

    private fun shell(command: String) = ParcelFileDescriptor.AutoCloseInputStream(
        instrumentation.uiAutomation.executeShellCommand(command),
    ).use { it.readBytes() }

    private fun scan(vararg files: File) {
        val done = CountDownLatch(files.size)
        MediaScannerConnection.scanFile(context, files.map { it.path }.toTypedArray(), null) { _, _ -> done.countDown() }
        check(done.await(30, TimeUnit.SECONDS)) { "The media scanner did not answer" }
    }

    @Test
    fun aPhotoHiddenByNomediaIsStillPresent() {
        assumeTrue(Build.VERSION.SDK_INT >= 30)
        assertFalse("This test must run before any that grants all files access", Environment.isExternalStorageManager())
        val permissions = if (Build.VERSION.SDK_INT >= 33) {
            listOf(Manifest.permission.READ_MEDIA_IMAGES, Manifest.permission.READ_MEDIA_VIDEO)
        } else {
            listOf(Manifest.permission.READ_EXTERNAL_STORAGE)
        }
        (permissions + Manifest.permission.ACCESS_MEDIA_LOCATION)
            .forEach { instrumentation.uiAutomation.grantRuntimePermission(context.packageName, it) }
        val relative = "Pictures/devicecloud-nomedia-${System.nanoTime()}"
        val folder = File(Environment.getExternalStorageDirectory(), relative)
        // Written by the shell: a photo of another app, as those of the camera.
        shell("mkdir -p ${folder.path}")
        shell("screencap -p ${folder.path}/a.png")
        try {
            scanVisibleMedia(context, File(folder, "a.png"))
            val platform = AndroidMediaPlatform(context)
            val reader = MediaStoreSourceReader(platform)
            val source = SourceRef(MediaStoreSourceReader.CLIENT_PATH)
            val entry = "interno/$relative/a.png"
            fun listed() = runBlocking { reader.enumerate(source).toList() }.any { it.relativePath == entry }
            val baseline = runBlocking { reader.probe(source, null) } as SourceProbe.Ok
            assertEquals(true, listed())

            shell("touch ${folder.path}/.nomedia")
            scan(File(folder, ".nomedia"), folder)

            assertEquals("The index was expected to hide the photo", false, listed())
            assertEquals(true, platform.exists("external_primary", "$relative/a.png"))
            assertEquals(false, platform.exists("external_primary", "$relative/gone.png"))
            val checks = runBlocking {
                reader.confirmMissing(
                    source,
                    "interno/$relative",
                    setOf("a.png", "gone.png"),
                    ProbeCache(mapOf(source to baseline.identity)),
                )
            }
            assertEquals(mapOf("a.png" to MissingCheck.Present, "gone.png" to MissingCheck.Missing), checks)
        } finally {
            shell("rm -rf ${folder.path}")
        }
    }
}
