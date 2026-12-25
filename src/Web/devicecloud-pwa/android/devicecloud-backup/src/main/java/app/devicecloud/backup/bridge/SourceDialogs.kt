package app.devicecloud.backup.bridge

import android.Manifest
import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.DocumentsContract
import android.provider.Settings
import app.devicecloud.backup.platform.PathAccess
import app.devicecloud.backup.platform.SafPermissions
import com.getcapacitor.JSObject
import com.getcapacitor.PluginCall
import java.util.concurrent.atomic.AtomicBoolean
import org.json.JSONArray

internal enum class PickKind(val action: String, val pathPrefix: String) {
    Folder(Intent.ACTION_OPEN_DOCUMENT_TREE, "tree"),
    Document(Intent.ACTION_OPEN_DOCUMENT, "document"),
}

/**
 * The system pickers and permission dialogs of the sources (app-android.md §4.2). [open] is the flag of the
 * one dialog of the process; a permission is only kept when the choice is accepted, so none is left orphaned.
 */
internal class SourceDialogs(
    private val context: Context,
    private val paths: PathAccess,
    private val open: AtomicBoolean,
    private val launchPicker: (PluginCall, Intent) -> Unit,
    private val requestMedia: (PluginCall, String) -> Unit,
    /** Whether Android no longer shows the dialog of a permission that is denied. */
    private val blocked: (String) -> Boolean,
    private val legacyStorage: () -> Boolean = {
        Build.VERSION.SDK_INT == Build.VERSION_CODES.Q && Environment.isExternalStorageLegacy()
    },
) {
    /** The dialog on screen; [kind] is null for the one of the media permission. */
    private class Pending(val call: PluginCall, val kind: PickKind?, val regrantFor: String?)

    /** Set on the thread of the plugin and read on the main one, where Android answers. */
    @Volatile
    private var pending: Pending? = null

    fun pick(call: PluginCall, kind: PickKind) {
        val regrantFor = call.getString("regrantFor")
        // The page gives it: only what this picker can give back opens it.
        val initial = regrantFor?.let { documentId(kind, Uri.parse(it)) ?: throw BridgeError("regrant_mismatch") }
        val intent = Intent(kind.action).putExtra(Intent.EXTRA_LOCAL_ONLY, true)
        if (kind == PickKind.Document) intent.addCategory(Intent.CATEGORY_OPENABLE).setType("*/*")
        // The picker ignores a tree URI: it opens at the document URI of the same folder.
        initial?.let {
            intent.putExtra(DocumentsContract.EXTRA_INITIAL_URI, DocumentsContract.buildDocumentUri(STORAGE, it))
        }
        show(Pending(call, kind, regrantFor)) { launchPicker(call, intent) }
    }

    fun onPicked(resultCode: Int, data: Intent?) {
        // A result that this screen did not ask for has no page to answer: its permission is not kept.
        val asked = pending ?: return
        val kind = asked.kind ?: return
        close()
        try {
            val uri = data?.data?.takeIf { resultCode == android.app.Activity.RESULT_OK }
                ?: throw BridgeError("cancelled_by_user")
            asked.call.resolve(chosen(kind, uri, asked.regrantFor))
        } catch (error: BridgeError) {
            asked.call.reject(error.code.orEmpty(), error.code.orEmpty())
        }
    }

    fun requestMedia(call: PluginCall) =
        show(Pending(call, null, null)) { requestMedia(call, mediaAlias(Build.VERSION.SDK_INT)) }

    fun onMediaAnswered(call: PluginCall) {
        if (pending?.let { it.kind == null } == true) close()
        val missing = AndroidSourceAccess(context).missing(AndroidSourceAccess.MEDIA_LIBRARY)
        val images = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            Manifest.permission.READ_MEDIA_IMAGES
        } else {
            Manifest.permission.READ_EXTERNAL_STORAGE
        }
        val noMoreDialogs = ("media" in missing && blocked(images)) ||
            ("media_location" in missing && blocked(Manifest.permission.ACCESS_MEDIA_LOCATION))
        call.resolve(JSObject().put("missingPermissions", JSONArray(missing)).put("blocked", noMoreDialogs))
    }

    fun allFilesAccess(): JSObject = JSObject()
        .put("granted", paths.canRead())
        .put("available", Build.VERSION.SDK_INT >= Build.VERSION_CODES.R || legacyStorage())

    /** The screen where all files access is given; Android 10 only has the one of the app. */
    fun allFilesSettings(): Intent {
        val action = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION
        } else {
            Settings.ACTION_APPLICATION_DETAILS_SETTINGS
        }
        return Intent(action, Uri.fromParts("package", context.packageName, null))
    }

    /** Some systems do not have the screen of one app: the list of apps with all files access is opened. */
    fun openAllFilesSettings(start: (Intent) -> Unit) {
        try {
            start(allFilesSettings())
        } catch (error: ActivityNotFoundException) {
            if (Build.VERSION.SDK_INT < Build.VERSION_CODES.R) throw error
            start(Intent(Settings.ACTION_MANAGE_ALL_FILES_ACCESS_PERMISSION))
        }
    }

    /** The screen is destroyed: its dialog no longer has a page to answer. */
    fun dispose() {
        val asked = pending ?: return
        close()
        asked.call.reject("cancelled_by_user", "cancelled_by_user")
    }

    private fun show(dialog: Pending, launch: () -> Unit) {
        if (!open.compareAndSet(false, true)) throw BridgeError("cancelled_by_user")
        pending = dialog
        try {
            launch()
        } catch (error: RuntimeException) {
            close()
            throw BridgeError(null)
        }
    }

    private fun close() {
        pending = null
        open.set(false)
    }

    private fun chosen(kind: PickKind, uri: Uri, regrantFor: String?): JSObject {
        if (regrantFor != null && uri.toString() != regrantFor) throw BridgeError("regrant_mismatch")
        val id = documentId(kind, uri) ?: throw BridgeError("unsupported_provider")
        val volume = id.substringBefore(':')
        val path = id.substringAfter(':')
        val segments = if (path.isEmpty()) emptyList() else path.split('/')
        if (':' !in id || segments.any { it.isEmpty() || it == "." || it == ".." } || isProtected(volume, segments)) {
            throw BridgeError("unsupported_provider")
        }
        // A source whose permission is given again keeps its clientPath, also with all files access (N7).
        val direct = if (regrantFor == null && paths.canRead()) directPath(volume, path) else null
        if (direct == null) {
            try {
                SafPermissions(context).take(uri)
            } catch (_: SecurityException) {
                throw BridgeError("permission_denied")
            }
        }
        val name = segments.lastOrNull() ?: when (volume) {
            "primary" -> "Almacenamiento interno"
            "home" -> "Documents"
            else -> volume
        }
        val result = JSObject().put("clientPath", direct ?: uri.toString()).put("displayName", name)
        return if (kind == PickKind.Folder) result.put("local", true) else result
    }

    /** Only the root is canonicalized (N8): what is under it keeps the bytes of the picker. */
    private fun directPath(volume: String, path: String): String? {
        val root = paths.root(volume)?.let { runCatching { paths.canonical(it) }.getOrNull() } ?: return null
        return if (path.isEmpty()) root else "$root/$path"
    }

    /** `Android/data` and `Android/obb` of a volume, which belong to other apps. */
    private fun isProtected(volume: String, segments: List<String>): Boolean =
        volume != "home" && segments.size >= 2 && segments[0].equals("Android", ignoreCase = true) &&
            (segments[1].equals("data", ignoreCase = true) || segments[1].equals("obb", ignoreCase = true))

    /** The id of a tree or document URI of the storage provider, the only one accepted (§4.1); else null. */
    private fun documentId(kind: PickKind, uri: Uri): String? {
        if (uri.scheme != "content" || uri.authority != STORAGE) return null
        val segments = uri.pathSegments
        return segments.getOrNull(1)?.takeIf { segments.size == 2 && segments[0] == kind.pathPrefix }
    }

    companion object {
        private const val STORAGE = "com.android.externalstorage.documents"

        /** The alias of the permissions of media that the plugin declares for the Android version. */
        fun mediaAlias(sdk: Int): String = when {
            sdk >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE -> "media34"
            sdk >= Build.VERSION_CODES.TIRAMISU -> "media33"
            else -> "mediaLegacy"
        }
    }
}
