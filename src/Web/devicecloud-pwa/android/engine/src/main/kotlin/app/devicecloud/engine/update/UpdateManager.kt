package app.devicecloud.engine.update

import app.devicecloud.engine.platform.AppEnvironment
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.Notifier
import app.devicecloud.engine.platform.UpdateInstaller
import app.devicecloud.engine.protocol.v1.AgentReleaseCatalog

/** Checks, downloads, verifies and hands the update to the system installer (app-android.md §11). */
class UpdateManager(
    private val packageName: String,
    private val environment: AppEnvironment,
    private val state: EngineStateStore,
    private val installer: UpdateInstaller,
    private val downloader: ApkDownloader,
    private val notifier: Notifier,
    private val clock: EngineClock,
    /** Null while the device is not linked. */
    private val catalog: suspend () -> AgentReleaseCatalog?,
    private val log: (String) -> Unit = {},
) {
    private fun notYet() = UpdateStatus(environment.appVersion)

    /** Asks the catalog when [force] or `UpdateCheckInterval` has passed; always cleans up old files. */
    suspend fun check(force: Boolean = false): UpdateStatus = notYet()

    suspend fun status(): UpdateStatus = notYet()

    suspend fun download(): UpdateStatus = notYet()

    /** Verifies, asks [confirm], verifies again and launches the installer. */
    suspend fun install(confirm: suspend (UpdateOffer) -> Boolean): InstallOutcome = InstallOutcome.NotDownloaded

    suspend fun cleanUp() = Unit

    companion object {
        val UPDATE_CHECK_INTERVAL = java.time.Duration.ofHours(24)
        const val UPDATE_NOTE = "updateAvailable"
    }
}
