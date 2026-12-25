package app.devicecloud.backup.platform

import android.Manifest
import android.content.Context
import android.os.Build
import android.os.Environment
import app.devicecloud.engine.platform.SourceRef
import app.devicecloud.engine.platform.contract.ListingFailure
import androidx.test.platform.app.InstrumentationRegistry
import java.io.File

/** A folder of the real shared storage, read by path with the permission that the reader needs. */
internal object PathDevice {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    val context: Context get() = SafDevice.context
    val storage: File = Environment.getExternalStorageDirectory()
    val root = File(storage, "Documents/dc-path")
    val source = SourceRef(root.path)

    /**
     * All files access is only granted here: taking it back kills the process, so a withdrawn
     * permission is simulated with [FaultyPathAccess].
     */
    fun allowAccess() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            SafDevice.shell("appops set --uid ${context.packageName} MANAGE_EXTERNAL_STORAGE allow")
        } else {
            instrumentation.uiAutomation.run {
                grantRuntimePermission(context.packageName, Manifest.permission.READ_EXTERNAL_STORAGE)
                grantRuntimePermission(context.packageName, Manifest.permission.WRITE_EXTERNAL_STORAGE)
            }
        }
    }

    fun emptyRoot() {
        allowAccess()
        SafDevice.createEmpty(root) {
            storage.resolve("Documents").listFiles { file -> file.name.startsWith(root.name) }
                ?.forEach { it.deleteRecursively() }
        }
    }

    /** The old folder stays, so that its inode cannot be given to the new one. */
    fun recreateRoot() {
        check(root.renameTo(File(root.parentFile, "${root.name}-old-${System.nanoTime()}")))
        check(root.mkdir())
    }
}

/** The real system calls, with the failures that the storage cannot be made to give. */
internal class FaultyPathAccess(context: Context) : PathAccess(context) {
    var granted = true
    var mounted = true
    var failStat: String? = null
    val failListings = mutableMapOf<String, ListingFailure>()
    private val pendingActions = mutableMapOf<String, () -> Unit>()

    fun duringNextListing(path: String, action: () -> Unit) {
        pendingActions[path] = action
    }

    override fun canRead() = granted && super.canRead()

    override fun volume(path: String): String? = if (mounted) super.volume(path) else null

    override fun stat(path: String): PathStat? {
        if (path == failStat) throw java.io.IOException("Injected failure")
        return super.stat(path)
    }

    override fun list(path: String): Array<String>? = when (failListings[path]) {
        null -> super.list(path).also { pendingActions.remove(path)?.invoke() }
        ListingFailure.NullFileList -> null
        ListingFailure.SecurityError -> throw SecurityException("Injected failure")
        else -> throw IllegalStateException("Injected failure")
    }
}
