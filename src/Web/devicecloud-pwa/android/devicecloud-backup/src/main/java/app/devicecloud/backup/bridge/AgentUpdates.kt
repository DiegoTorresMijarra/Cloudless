package app.devicecloud.backup.bridge

import android.app.Activity
import android.content.Context
import android.util.Log
import app.devicecloud.backup.platform.AndroidUpdateInstaller
import app.devicecloud.engine.http.HttpChannel
import app.devicecloud.engine.platform.AppEnvironment
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.Notifier
import app.devicecloud.engine.protocol.HttpAgentReleaseClient
import app.devicecloud.engine.update.ApkDownloader
import app.devicecloud.engine.update.UpdateException
import app.devicecloud.engine.update.UpdateFailure
import app.devicecloud.engine.update.UpdateManager
import kotlin.coroutines.cancellation.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withContext

/** The update of the app (app-android.md §11); [channel] is null without a linked Device. */
internal fun agentUpdates(
    context: Context,
    environment: AppEnvironment,
    store: EngineStateStore,
    notifier: Notifier,
    clock: EngineClock,
    channel: suspend () -> HttpChannel?,
): UpdateManager = UpdateManager(
    context.packageName,
    environment,
    store,
    AndroidUpdateInstaller(context),
    // Asked for on the thread of the download, which is one of I/O.
    ApkDownloader({ runBlocking { channel() } ?: throw UpdateException(UpdateFailure.Network, "Not linked") }),
    notifier,
    clock,
    { channel()?.let { withContext(Dispatchers.IO) { HttpAgentReleaseClient(it).getCatalog() } } },
)

internal fun AgentGraph.updateBridge(activity: () -> Activity?) =
    UpdateBridge(updates, NativeUpdateDialogs(activity), ::logUpdateFailure)

/** The check nobody asked for: a failure is only logged. */
internal suspend fun UpdateManager.checkInBackground(log: (String, Exception) -> Unit) {
    try {
        check()
    } catch (cancelled: CancellationException) {
        throw cancelled
    } catch (failed: Exception) {
        log("The update check failed", failed)
    }
}

internal fun logUpdateFailure(message: String, error: Exception) {
    Log.w("Updates", message, error)
}
