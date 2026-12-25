package app.devicecloud.backup.bridge

import app.devicecloud.engine.update.InstallOutcome
import app.devicecloud.engine.update.UpdateException
import app.devicecloud.engine.update.UpdateManager
import app.devicecloud.engine.update.UpdateOffer
import app.devicecloud.engine.update.UpdateStatus
import com.getcapacitor.JSObject
import kotlinx.coroutines.CancellationException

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
    suspend fun check(): JSObject = coded { updates.check(force = true) }

    suspend fun download(): JSObject = coded { updates.download() }

    suspend fun install(): JSObject = coded {
        when (updates.install(dialogs::confirmInstall)) {
            InstallOutcome.Cancelled -> throw BridgeError("cancelled_by_user")
            InstallOutcome.UnknownSourcesNotAllowed -> {
                dialogs.explainUnknownSources()
                throw BridgeError("unknown_sources_not_allowed")
            }
            InstallOutcome.Launched, InstallOutcome.NotDownloaded -> updates.status()
        }
    }

    /** At start and in the tick: nobody is waiting for the answer. */
    suspend fun checkQuietly() {
        try {
            updates.check()
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (failed: Exception) {
            log("The update check failed", failed)
        }
    }

    /** A failure without a bridge code is read from the status. */
    private suspend fun coded(action: suspend () -> UpdateStatus): JSObject = toJson(
        try {
            action()
        } catch (failed: UpdateException) {
            failed.failure.code?.let { throw BridgeError(it) }
            updates.status()
        },
    )

    private fun toJson(status: UpdateStatus): JSObject {
        val json = JSObject()
            .put("installedVersion", status.installedVersion)
            .put("downloaded", status.downloaded)
        status.available?.let {
            json.put("available", JSObject().put("version", it.version).put("sizeBytes", it.size.toInt()))
        }
        status.failure?.let { json.put("failure", it.reason) }
        return json
    }
}
