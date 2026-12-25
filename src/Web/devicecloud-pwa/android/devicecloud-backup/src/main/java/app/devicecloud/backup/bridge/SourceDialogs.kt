package app.devicecloud.backup.bridge

import android.content.Context
import android.content.Intent
import app.devicecloud.backup.platform.PathAccess
import com.getcapacitor.JSObject
import com.getcapacitor.PluginCall
import java.util.concurrent.atomic.AtomicBoolean

internal enum class PickKind { Folder, Document }

/** The system pickers and permission dialogs of the sources (app-android.md §4.2). */
internal class SourceDialogs(
    private val context: Context,
    private val paths: PathAccess,
    private val open: AtomicBoolean,
    private val launchPicker: (PluginCall, Intent) -> Unit,
    private val requestMedia: (PluginCall, String) -> Unit,
    private val blocked: (String) -> Boolean,
    private val legacyStorage: () -> Boolean = { false },
) {
    fun pick(call: PluginCall, kind: PickKind): Unit = throw BridgeError(null)

    fun onPicked(resultCode: Int, data: Intent?) = Unit

    fun requestMedia(call: PluginCall): Unit = throw BridgeError(null)

    fun onMediaAnswered(call: PluginCall) = Unit

    fun allFilesAccess(): JSObject = JSObject()

    fun allFilesSettings(): Intent = Intent()

    fun dispose() = Unit

    companion object {
        fun mediaAlias(sdk: Int): String = ""
    }
}
