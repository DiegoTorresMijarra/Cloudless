package app.devicecloud.engine.update

import app.devicecloud.engine.alert.protocolRefused
import app.devicecloud.engine.platform.AlertKind
import app.devicecloud.engine.platform.AlertState
import app.devicecloud.engine.platform.ApkChanged
import app.devicecloud.engine.platform.ApkUnreadable
import app.devicecloud.engine.platform.AppEnvironment
import app.devicecloud.engine.platform.EngineAlert
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.InstallLaunch
import app.devicecloud.engine.platform.LocalFile
import app.devicecloud.engine.platform.Notifier
import app.devicecloud.engine.platform.Severity
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.platform.StatusNote
import app.devicecloud.engine.platform.UpdateInstaller
import app.devicecloud.engine.protocol.v1.AgentReleaseCatalog
import app.devicecloud.engine.protocol.v1.ContentHash
import java.io.File
import java.io.IOException
import java.time.Duration
import java.time.Instant
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import org.json.JSONObject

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
    private val directory get() = File(environment.paths.updatesDirectory)

    /**
     * Asks the catalog when [force] or `UpdateCheckInterval` has passed; always cleans up old files.
     * A catalog that cannot be read is only an error when the user asked for it.
     */
    suspend fun check(force: Boolean = false): UpdateStatus = lock.withLock {
        cleanUpLocked()
        askToUpdateIfRejected()
        if (!force && !due()) return@withLock status()
        val published = try {
            catalog()
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (failed: Exception) {
            log("The release catalog could not be read: ${failed.message}")
            if (force) throw UpdateException(UpdateFailure.Network, "The release catalog could not be read", failed)
            return@withLock status()
        } ?: return@withLock status()
        val offer = UpdateRules.offer(published, installedApp())
        val now = clock.wallNow()
        val replaced = state.transaction {
            val previous = updateState(OFFER)
            val next = offer?.let(::toJson)
            if (previous != next) putUpdateState(FAILURE, null)
            putUpdateState(OFFER, next)
            putUpdateState(CHECKED_AT, now.toString())
            previous?.let(::fromJson)?.version.takeIf { it != offer?.version }
        }
        replaced?.let { notifier.clear(AlertKind.UpdateAvailable, it) }
        cleanUpLocked()
        if (offer != null) alertOnce(AlertKind.UpdateAvailable, offer.version)
        status()
    }

    suspend fun status(): UpdateStatus {
        val (offer, failure) = state.transaction { current() to updateState(FAILURE) }
        return UpdateStatus(
            installedVersion = environment.appVersion,
            available = offer,
            downloaded = offer != null && ApkDownloader.apkFile(offer, directory).length() == offer.size,
            failure = UpdateFailure.entries.firstOrNull { it.reason == failure },
        )
    }

    /** Downloads and verifies the offered APK; a file that fails any requirement is deleted. */
    suspend fun download(): UpdateStatus = lock.withLock {
        val offer = state.transaction { current() } ?: return@withLock status()
        state.transaction { putUpdateState(FAILURE, null) }
        recordingFailures(offer) {
            val file = withContext(Dispatchers.IO) { downloader.download(offer, directory) }
            verify(file, offer)
        }
        status()
    }

    /** Verifies, asks [confirm], verifies again and launches the installer. */
    suspend fun install(confirm: suspend (UpdateOffer) -> Boolean): InstallOutcome {
        val offer = lock.withLock { verifiedOffer() } ?: return InstallOutcome.NotDownloaded
        if (!confirm(offer)) return InstallOutcome.Cancelled
        return lock.withLock {
            // Whatever happened while the user was deciding, only what is verified now is installed.
            if (verifiedOffer() != offer) return@withLock InstallOutcome.NotDownloaded
            val file = ApkDownloader.apkFile(offer, directory)
            recordingFailures(offer) {
                val launch = try {
                    installer.launchInstall(LocalFile(file.path), offer.sha256)
                } catch (changed: ApkChanged) {
                    throw UpdateException(UpdateFailure.Integrity, "The file changed before installing", changed)
                } catch (failed: IOException) {
                    // The installer copies the file into its own storage: what fails there is the space.
                    throw UpdateException(UpdateFailure.DiskFull, "The file could not be handed to the installer", failed)
                }
                when (launch) {
                    InstallLaunch.Launched -> InstallOutcome.Launched
                    InstallLaunch.NeedsUnknownSourcesPermission -> InstallOutcome.UnknownSourcesNotAllowed
                }
            }
        }
    }

    /** Removes what is not the pending update: at start and after updating (§11). */
    suspend fun cleanUp() = lock.withLock { cleanUpLocked() }

    private suspend fun verifiedOffer(): UpdateOffer? {
        val offer = state.transaction { current() } ?: return null
        val file = ApkDownloader.apkFile(offer, directory)
        if (!file.exists()) return null
        recordingFailures(offer) { verify(file, offer) }
        return offer
    }

    private suspend fun verify(file: File, offer: UpdateOffer) {
        if (!withContext(Dispatchers.IO) { ApkDownloader.matches(file, offer) }) {
            throw UpdateException(UpdateFailure.Integrity, "The file is not the one of the catalog")
        }
        val inspection = try {
            installer.inspectApk(LocalFile(file.path))
        } catch (unreadable: ApkUnreadable) {
            throw UpdateException(UpdateFailure.Unreadable, "The file cannot be read as an APK", unreadable)
        }
        UpdateRules.reject(inspection, installedApp())?.let {
            throw UpdateException(it, "The APK was refused")
        }
    }

    /** A refused file is deleted; a cut download stays to be resumed. */
    private suspend fun <T> recordingFailures(offer: UpdateOffer, block: suspend () -> T): T = try {
        block()
    } catch (failed: UpdateException) {
        if (failed.failure != UpdateFailure.Network) {
            ApkDownloader.apkFile(offer, directory).delete()
            ApkDownloader.partFile(offer, directory).delete()
        }
        log("Update ${offer.version} not installed (${failed.failure.reason}): ${failed.message}")
        state.transaction { putUpdateState(FAILURE, failed.failure.reason) }
        throw failed
    }

    private fun installedApp() = InstalledApp(
        packageName,
        environment.appVersion,
        environment.versionCode,
        environment.sdkInt,
        installer.ownSigningCertificatesSha256(),
    )

    private suspend fun due(): Boolean {
        val last = state.transaction { updateState(CHECKED_AT) }?.let(Instant::parse) ?: return true
        val now = clock.wallNow()
        return now < last || Duration.between(last, now) >= UPDATE_CHECK_INTERVAL
    }

    private suspend fun cleanUpLocked() {
        var gone: String? = null
        val offer = state.transaction {
            val offer = current()
            if (offer == null) {
                // Reached or passed by the installed app: its notification says nothing any more.
                gone = updateState(OFFER)?.let(::fromJson)?.version
                putUpdateState(OFFER, null)
                putUpdateState(FAILURE, null)
                deleteStatusNote(UPDATE_NOTE)
            } else {
                val json = JSONObject().put("version", offer.version).toString()
                putStatusNote(StatusNote(UPDATE_NOTE, Severity.Info, json, clock.wallNow()))
            }
            offer
        }
        gone?.let { notifier.clear(AlertKind.UpdateAvailable, it) }
        val keep = offer?.let {
            setOf(ApkDownloader.apkFile(it, directory).name, ApkDownloader.partFile(it, directory).name)
        }.orEmpty()
        directory.listFiles()?.filterNot { it.name in keep }?.forEach { it.deleteRecursively() }
    }

    /** The stored offer, unless the app already reached it. */
    private fun StateTransaction.current(): UpdateOffer? =
        updateState(OFFER)?.let(::fromJson)?.takeIf { it.versionCode > environment.versionCode }

    /** The engine stops syncing on a `426`; the user is told once per installed version (§11). */
    private suspend fun askToUpdateIfRejected() {
        if (state.transaction { protocolRefused(environment.appVersion) }) {
            alertOnce(AlertKind.ProtocolUnsupported, environment.appVersion)
        }
    }

    private suspend fun alertOnce(kind: AlertKind, key: String) {
        val now = clock.wallNow()
        val first = state.transaction {
            (alertState(kind, key) == null).also { if (it) putAlertState(AlertState(kind, key, now)) }
        }
        if (first) notifier.alert(EngineAlert(kind, key))
    }

    private fun toJson(offer: UpdateOffer): String = JSONObject()
        .put("version", offer.version)
        .put("versionCode", offer.versionCode)
        .put("fileName", offer.fileName)
        .put("size", offer.size)
        .put("sha256", offer.sha256.toString())
        .toString()

    private fun fromJson(text: String): UpdateOffer = JSONObject(text).let {
        UpdateOffer(
            it.getString("version"),
            it.getLong("versionCode"),
            it.getString("fileName"),
            it.getLong("size"),
            ContentHash.parse(it.getString("sha256")),
        )
    }

    companion object {
        val UPDATE_CHECK_INTERVAL: Duration = Duration.ofHours(24)
        const val UPDATE_NOTE = "updateAvailable"

        private const val OFFER = "offer"
        private const val CHECKED_AT = "checkedAt"
        private const val FAILURE = "failure"

        /** One per process: nothing replaces a file while another call verifies or installs it. */
        private val lock = Mutex()
    }
}
