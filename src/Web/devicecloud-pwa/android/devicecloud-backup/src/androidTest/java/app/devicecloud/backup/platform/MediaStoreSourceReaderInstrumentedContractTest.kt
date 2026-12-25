package app.devicecloud.backup.platform

import android.Manifest
import android.media.MediaScannerConnection
import android.os.Build
import android.os.Environment
import android.os.ParcelFileDescriptor
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import app.devicecloud.engine.platform.SourceRef
import app.devicecloud.engine.platform.contract.ListingFailure
import app.devicecloud.engine.platform.contract.SourceCapability
import app.devicecloud.engine.platform.contract.SourceReaderContract
import app.devicecloud.engine.platform.contract.SourceReaderHarness
import java.io.File
import java.io.IOException
import java.time.Instant
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import org.junit.runner.RunWith

private const val PRIMARY = "external_primary"
private const val SECOND = "1a2b-3c4d"

/**
 * The real MediaStore and disk under a folder of the test, plus what an emulator cannot be made to do:
 * permissions taken away, a volume removed, failures, and a second volume that only exists in memory.
 */
private class DeviceUnderTest(private val real: MediaPlatform, private val folder: String) : MediaPlatform {
    val card = FakeMediaPlatform()
    var access: MediaAccess? = null
    var primaryMounted = true
    var rebuilt = 0
    var direct = true
    var failProbe = false
    val failures = mutableMapOf<String, ListingFailure>()
    val pending = mutableSetOf<String>()
    val hidden = mutableSetOf<String>()
    var duringListing: Pair<String, () -> Unit>? = null

    override fun access() = access ?: real.access()

    override fun originalsReadable() = real.originalsReadable()

    override fun volumes(): Set<String> {
        check(!failProbe) { "Injected probe failure" }
        val primary = if (primaryMounted) real.volumes().filter { it == PRIMARY } else emptyList()
        return (primary + card.volumes()).toSet()
    }

    override fun version(volume: String) =
        if (volume == PRIMARY) real.version(volume) + "#$rebuilt" else card.version(volume)

    override fun directFileAccess() = direct && real.directFileAccess()

    override fun media(volume: String): MediaRows? {
        if (volume != PRIMARY) return card.media(volume)
        return real.media(volume)?.let { rows ->
            listed(rows) { it.folder == folder || it.folder.startsWith("$folder/") }
        }
    }

    override fun folderRows(volume: String, folder: String, name: String?): MediaRows? {
        if (volume != PRIMARY) return card.folderRows(volume, folder, name)
        when (failureOf(folder)) {
            ListingFailure.NullCursor -> return null
            ListingFailure.Exception -> throw IllegalStateException("Injected query failure")
            ListingFailure.SecurityError -> throw SecurityException("Injected query failure")
            else -> Unit
        }
        val rows = real.folderRows(volume, folder, name) ?: return null
        val waiting = pending.filter { it.substringBeforeLast('/').equals(folder, true) }
            .filter { name == null || it.substringAfterLast('/').equals(name, true) }
            .map { MediaRow(-1, folder, it.substringAfterLast('/'), 0, 0, 0, pending = true) }
        return listed(rows, waiting) { true }
    }

    private fun listed(rows: MediaRows, more: List<MediaRow> = emptyList(), keep: (MediaRow) -> Boolean): MediaRows {
        val found = rows.use { generateSequence(it::next).toList() }
            .filter { keep(it) && "${it.folder}/${it.name}" !in hidden } + more
        return object : MediaRows {
            private val next = found.iterator()
            override val count = found.size

            override fun next() = if (next.hasNext()) next.next() else null

            override fun close() = Unit
        }
    }

    override fun list(volume: String, folder: String): List<String>? {
        if (volume != PRIMARY) return card.list(volume, folder)
        when (failureOf(folder)) {
            ListingFailure.NullFileList -> return null
            ListingFailure.Exception -> throw IOException("Injected listing failure")
            ListingFailure.SecurityError -> throw SecurityException("Injected listing failure")
            else -> Unit
        }
        return real.list(volume, folder).also {
            duringListing?.takeIf { (path, _) -> path == folder }?.let { (_, action) ->
                duringListing = null
                action()
            }
        }
    }

    override fun isDirectory(volume: String, path: String) =
        if (volume == PRIMARY) real.isDirectory(volume, path) else card.isDirectory(volume, path)

    override fun exists(volume: String, path: String) =
        if (volume == PRIMARY) real.exists(volume, path) else card.exists(volume, path)

    override fun row(volume: String, id: Long): MediaRows? {
        if (volume != PRIMARY) return card.row(volume, id)
        return real.row(volume, id)?.let { rows -> listed(rows) { true } }
    }

    override fun open(volume: String, id: Long) =
        if (volume == PRIMARY) real.open(volume, id) else card.open(volume, id)

    private fun failureOf(folder: String) =
        failures.entries.firstOrNull { folder == it.key || folder.startsWith("${it.key}/") }?.value
}

/** The contract of `SourceReader` with the MediaStore adapter on a device, with media inserted by the test. */
@RunWith(AndroidJUnit4::class)
class MediaStoreSourceReaderInstrumentedContractTest : SourceReaderContract() {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val context = instrumentation.targetContext

    private fun shell(command: String) = ParcelFileDescriptor.AutoCloseInputStream(
        instrumentation.uiAutomation.executeShellCommand(command),
    ).use { it.readBytes() }

    /** Permissions are only granted: taking one away kills the process of the test. */
    private fun allowMedia() {
        val permissions = when {
            Build.VERSION.SDK_INT >= 33 -> listOf(Manifest.permission.READ_MEDIA_IMAGES, Manifest.permission.READ_MEDIA_VIDEO)
            Build.VERSION.SDK_INT >= 30 -> listOf(Manifest.permission.READ_EXTERNAL_STORAGE)
            else -> listOf(Manifest.permission.READ_EXTERNAL_STORAGE, Manifest.permission.WRITE_EXTERNAL_STORAGE)
        }
        (permissions + Manifest.permission.ACCESS_MEDIA_LOCATION)
            .forEach { instrumentation.uiAutomation.grantRuntimePermission(context.packageName, it) }
        if (Build.VERSION.SDK_INT >= 30) shell("appops set ${context.packageName} MANAGE_EXTERNAL_STORAGE allow")
    }

    private fun scan(vararg files: File) {
        val done = CountDownLatch(files.size)
        MediaScannerConnection.scanFile(context, files.map { it.path }.toTypedArray(), null) { _, _ -> done.countDown() }
        check(done.await(30, TimeUnit.SECONDS)) { "The media scanner did not answer" }
    }

    override fun newHarness(): SourceReaderHarness {
        allowMedia()
        val folder = "Pictures/devicecloud-test-${System.nanoTime()}"
        val volumeRoot = Environment.getExternalStorageDirectory()
        val device = DeviceUnderTest(AndroidMediaPlatform(context), folder)
        File(volumeRoot, folder).mkdirs()

        return object : SourceReaderHarness() {
            override val reader = MediaStoreSourceReader(device)
            override val source = SourceRef(MediaStoreSourceReader.CLIENT_PATH)
            override val foreignClientPath = "content://com.android.externalstorage.documents/tree/primary%3ADCIM"
            override val base = "interno/$folder/"
            override val secondBase = "sd-$SECOND/DCIM/"
            override val unsupported = MEDIA_STORE_LACKS

            override fun fileName(stem: String) = "$stem.jpg"

            /** Path under the root of the primary volume, or under the card. */
            private fun inPrimary(path: String) = path.removePrefix("interno/").trimEnd('/')

            private fun inCard(path: String) = path.removePrefix("sd-$SECOND/")

            private fun file(path: String) = File(volumeRoot, inPrimary(path))

            override fun write(path: String, content: ByteArray, mtime: Instant) {
                if (path.startsWith("sd-")) {
                    device.card.files.write(SECOND, inCard(path), content, mtime)
                    return
                }
                val file = file(path)
                file.parentFile?.mkdirs()
                file.writeBytes(content)
                check(file.setLastModified(mtime.toEpochMilli()))
                scan(file)
            }

            override fun delete(path: String) {
                if (path.startsWith("sd-")) {
                    device.card.files.delete(SECOND, inCard(path))
                    return
                }
                val file = file(path)
                val gone = file.walkBottomUp().toList()
                file.deleteRecursively()
                scan(*gone.toTypedArray())
            }

            override fun deleteRoot() = unmountVolume()

            override fun unmountVolume() {
                device.primaryMounted = false
            }

            override fun revokeAccess() {
                device.access = MediaAccess.Denied
            }

            override fun grantPartialAccessOnly() {
                device.access = MediaAccess.Partial
            }

            override fun changeIdentity() {
                device.rebuilt++
            }

            override fun failListing(path: String, failure: ListingFailure) {
                device.failures[inPrimary(path)] = failure
            }

            override fun mountSecondVolume() = device.card.files.mount(SECOND)

            override fun unmountSecondVolume() = device.card.files.unmount(SECOND)

            override fun changeSecondVolumeIdentity() = device.card.files.rebuildMediaStore(SECOND)

            override fun makePending(path: String) {
                val file = file(path)
                check(file.renameTo(File(file.parentFile, ".pending-1700000000-${file.name}")))
                scan(file)
                device.pending += inPrimary(path)
            }

            override fun loseDirectFileAccess() {
                device.direct = false
            }

            override fun failProbe() {
                device.failProbe = true
            }

            override fun duringNextListing(path: String, action: () -> Unit) {
                device.duringListing = inPrimary(path) to action
            }

            override fun hideFromIndex(path: String) {
                device.hidden += inPrimary(path)
            }
        }
    }
}
