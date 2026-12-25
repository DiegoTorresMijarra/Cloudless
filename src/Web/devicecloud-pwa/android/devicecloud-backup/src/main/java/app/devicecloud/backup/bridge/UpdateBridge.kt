package app.devicecloud.backup.bridge

import app.devicecloud.engine.update.UpdateManager
import app.devicecloud.engine.update.UpdateOffer
import com.getcapacitor.JSObject

/** What the update asks the user natively. */
interface UpdateDialogs {
    suspend fun confirmInstall(offer: UpdateOffer): Boolean

    /** Why the permission for unknown sources is needed, with the way to its screen. */
    suspend fun explainUnknownSources()
}

/** The update methods of the bridge (app-android.md §9 and §11). */
class UpdateBridge(
    private val updates: UpdateManager,
    private val dialogs: UpdateDialogs,
    private val log: (String, Exception) -> Unit = { _, _ -> },
) {
    suspend fun check(): JSObject = JSObject()

    suspend fun download(): JSObject = JSObject()

    suspend fun install(): JSObject = JSObject()

    /** At start and in the tick: nobody is waiting for the answer. */
    suspend fun checkQuietly() = Unit
}
