package app.devicecloud.backup.platform

import android.Manifest
import android.content.Context
import android.content.Intent
import android.os.Build
import android.os.Environment
import android.os.ParcelFileDescriptor
import android.os.SystemClock
import android.provider.DocumentsContract
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.By
import androidx.test.uiautomator.UiDevice
import androidx.test.uiautomator.Until
import app.devicecloud.engine.platform.SourceRef
import app.devicecloud.testing.Screen
import java.io.File
import java.time.Instant
import java.util.concurrent.TimeUnit

/** A folder of the real shared storage, and the permissions that the real picker grants on it. */
internal object SafDevice {
    const val AUTHORITY = "com.android.externalstorage.documents"
    const val FOLDER = "Documents/dc-saf"
    private const val TIMEOUT_MILLIS = 30_000L
    private const val PICKER_TIMEOUT_MILLIS = 60_000L
    private const val PICKER_ATTEMPT_MILLIS = 10_000L

    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    val context: Context = instrumentation.targetContext
    private val device = UiDevice.getInstance(instrumentation)
    val root = File(Environment.getExternalStorageDirectory(), FOLDER)

    fun shell(command: String): String =
        ParcelFileDescriptor.AutoCloseInputStream(instrumentation.uiAutomation.executeShellCommand(command))
            .use { it.readBytes().decodeToString() }

    fun emptyRoot() {
        allowFileAccess()
        createEmpty(root) { root.deleteRecursively() }
    }

    /**
     * Creates [folder] after [delete]. The storage is unmounted for a moment after a test changes the disks
     * of the device, so it is asked again until it takes the folder.
     */
    fun createEmpty(folder: File, delete: () -> Unit) {
        await("the shared storage to take $folder") {
            delete()
            true.takeIf { folder.mkdirs() }
        }
    }

    private fun allowFileAccess() {
        val name = context.packageName
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            shell("appops set --uid $name MANAGE_EXTERNAL_STORAGE allow")
        } else {
            instrumentation.uiAutomation.grantRuntimePermission(name, Manifest.permission.WRITE_EXTERNAL_STORAGE)
        }
    }

    fun write(file: File, content: ByteArray, mtime: Instant) {
        file.parentFile?.mkdirs()
        file.writeBytes(content)
        check(file.setLastModified(mtime.toEpochMilli())) { "Cannot set the mtime of $file" }
    }

    /** The tree source of [FOLDER], choosing it in the picker unless its permission is still granted. */
    fun tree(): SourceRef {
        val id = "primary:$FOLDER"
        val uri = DocumentsContract.buildTreeDocumentUri(AUTHORITY, id)
        return granted(uri.toString()) {
            choose(Intent.ACTION_OPEN_DOCUMENT_TREE, id) {
                // "Use this folder" and then "Allow": both are the positive button of their screen.
                device.wait(Until.findObject(By.res("android:id/button1").enabled(true)), 500)?.click()
            }
        }
    }

    /** The source of the tree `DCIM` of another volume, without any permission. */
    fun cardTree(uuid: String): SourceRef =
        SourceRef(DocumentsContract.buildTreeDocumentUri(AUTHORITY, "$uuid:DCIM").toString())

    /** The single document source of a file of [FOLDER], which must exist. */
    fun document(name: String): SourceRef {
        val uri = DocumentsContract.buildDocumentUri(AUTHORITY, "primary:$FOLDER/$name")
        return granted(uri.toString()) {
            choose(Intent.ACTION_OPEN_DOCUMENT, "primary:$FOLDER") {
                device.wait(Until.findObject(By.text(name)), 500)?.click()
            }
        }
    }

    private fun granted(clientPath: String, choose: () -> Unit): SourceRef {
        val held = context.contentResolver.persistedUriPermissions.any { it.uri.toString() == clientPath }
        if (!held) choose()
        return SourceRef(clientPath)
    }

    private fun choose(action: String, initialId: String, tap: () -> Unit) {
        PickerActivity.chosen.clear()
        val intent = Intent(context, PickerActivity::class.java)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TASK)
            .setData(DocumentsContract.buildDocumentUri(AUTHORITY, initialId))
            .putExtra(PickerActivity.EXTRA_PICKER_ACTION, action)
        val deadline = SystemClock.elapsedRealtime() + PICKER_TIMEOUT_MILLIS
        var nextAttempt = 0L
        while (PickerActivity.chosen.poll(100, TimeUnit.MILLISECONDS) == null) {
            val now = SystemClock.elapsedRealtime()
            check(now < deadline) { "The picker did not give $initialId. ${Screen.describe("picker")}" }
            if (now >= nextAttempt) {
                // A picker opened while the storage is unmounted shows "Recent" for good: it is opened again.
                context.startActivity(intent)
                nextAttempt = now + PICKER_ATTEMPT_MILLIS
            }
            runCatching(tap) // The picker may redraw between finding and tapping.
        }
    }

    /** Polls a real condition of the device. */
    fun <T : Any> await(what: String, value: () -> T?): T {
        val deadline = SystemClock.elapsedRealtime() + TIMEOUT_MILLIS
        while (true) {
            value()?.let { return it }
            check(SystemClock.elapsedRealtime() < deadline) { "Timed out waiting for $what. ${Screen.describe("await")}" }
            SystemClock.sleep(200)
        }
    }
}
