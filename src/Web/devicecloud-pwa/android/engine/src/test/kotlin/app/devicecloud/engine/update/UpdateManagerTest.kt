package app.devicecloud.engine.update

import app.devicecloud.engine.http.ChannelHarness
import app.devicecloud.engine.platform.AlertKind
import app.devicecloud.engine.platform.ApkInspection
import app.devicecloud.engine.platform.AppEnvironment
import app.devicecloud.engine.platform.EngineAlert
import app.devicecloud.engine.platform.EnginePaths
import app.devicecloud.engine.platform.LocalFile
import app.devicecloud.engine.platform.Notifier
import app.devicecloud.engine.platform.Severity
import app.devicecloud.engine.platform.StatusNote
import app.devicecloud.engine.platform.fakes.FakeEngineClock
import app.devicecloud.engine.platform.fakes.FakeUpdateInstaller
import app.devicecloud.engine.platform.fakes.InMemoryEngineStateStore
import app.devicecloud.engine.protocol.v1.AgentPackage
import app.devicecloud.engine.protocol.v1.AgentReleaseCatalog
import java.io.File
import java.io.IOException
import java.time.Duration
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

private const val PACKAGE = "app.devicecloud.android"

class UpdateManagerTest {
    @get:Rule val http = ChannelHarness()
    @get:Rule val temporary = TemporaryFolder()

    private val own = setOf("a1".repeat(32))
    private val store = InMemoryEngineStateStore()
    private val clock = FakeEngineClock()
    private val installer = FakeUpdateInstaller(own).apply {
        unknownSourcesAllowed = true
        contentOf = { hashOf(File(it.path).readBytes()) }
    }
    private val alerts = mutableListOf<EngineAlert>()
    private val cleared = mutableListOf<Pair<AlertKind, String>>()
    private val notifier = object : Notifier {
        override fun alert(alert: EngineAlert) {
            alerts += alert
        }

        override fun clear(kind: AlertKind, key: String) {
            cleared += kind to key
        }
    }
    private val log = mutableListOf<String>()
    private var installedVersion = "1.0.0"
    private var installedCode = 10000L
    private var published: AgentReleaseCatalog? = catalog("1.1.0")
    private var catalogRequests = 0

    private val environment = object : AppEnvironment {
        override val appVersion get() = installedVersion
        override val versionCode get() = installedCode
        override val abi = "arm64-v8a"
        override val sdkInt = 33
        override val paths by lazy { EnginePaths(temporary.root.path) }
        override val processBootId = "boot"
        override val legacyExternalStorage = false
    }

    private val manager by lazy {
        UpdateManager(
            PACKAGE, environment, store, installer, ApkDownloader({ http.channel }), notifier, clock,
            {
                catalogRequests++
                published
            },
            { log += it },
        )
    }

    private val directory get() = File(environment.paths.updatesDirectory)
    private val offer = offerOf()
    private val apk get() = ApkDownloader.apkFile(offer, directory)

    private fun catalog(version: String) = offerOf(version = version).let {
        AgentReleaseCatalog(
            version, null, null,
            listOf(
                AgentPackage(
                    "devicecloud-android", "android", "universal", "apk", it.fileName, it.size, it.sha256, "/d", "/s",
                    it.versionCode, 29, "FF:FF",
                ),
            ),
            null,
        )
    }

    /** What the system reads from the downloaded file. */
    private fun apkSays(inspection: ApkInspection = ApkInspection(PACKAGE, 10100, 29, own)) {
        installer.register(LocalFile(apk.path), inspection)
    }

    private fun files() = directory.listFiles().orEmpty().map { it.name }

    private fun <T> run(block: suspend UpdateManager.() -> T): T = runBlocking { manager.block() }

    private fun notes(): List<StatusNote> = runBlocking { store.transaction { statusNotes() } }

    private fun downloaded(): UpdateStatus {
        http.server.fallback = rangeServer(APK_BYTES)
        apkSays()
        run { check() }
        return run { download() }
    }

    private fun install(confirm: Boolean = true, onAsked: () -> Unit = {}) = runCatching {
        run {
            install {
                onAsked()
                confirm
            }
        }
    }

    @Test
    fun aNewerVersionLeavesANoteAndOneNotificationPerVersion() {
        val status = run { check() }
        run { check(force = true) }

        assertEquals("1.1.0", status.available?.version)
        assertEquals(listOf("updateAvailable" to Severity.Info), notes().map { it.key to it.severity })
        assertEquals(listOf(EngineAlert(AlertKind.UpdateAvailable, "1.1.0")), alerts)

        published = catalog("1.2.0")
        run { check(force = true) }

        assertEquals(listOf("1.1.0", "1.2.0"), alerts.map { it.key })
    }

    @Test
    fun theCatalogIsAskedAtMostOncePerIntervalUnlessForced() {
        run { check() }
        clock.advance(Duration.ofHours(23))
        run { check() }
        assertEquals(1, catalogRequests)

        clock.advance(Duration.ofHours(1))
        run { check() }
        assertEquals(2, catalogRequests)

        clock.setWall(clock.wallNow().minus(Duration.ofDays(3)))
        run { check() }
        assertEquals(3, catalogRequests)

        run { check(force = true) }
        assertEquals(4, catalogRequests)
    }

    @Test
    fun aCatalogThatCannotBeReadKeepsWhatWasKnownAndIsAskedAgain() {
        run { check() }
        val broken = UpdateManager(
            PACKAGE, environment, store, installer, ApkDownloader({ http.channel }), notifier, clock,
            { throw IOException("down") },
        )
        clock.advance(Duration.ofHours(25))

        val status = runCatching { runBlocking { broken.check() } }.getOrNull()

        assertEquals("1.1.0", status?.available?.version)
        run { check() }
        assertEquals(2, catalogRequests)
    }

    @Test
    fun aWithdrawnReleaseIsForgottenWithItsFile() {
        downloaded()
        published = AgentReleaseCatalog(null, null, null, emptyList(), null)

        val status = run { check(force = true) }

        assertNull(status.available)
        assertEquals(emptyList<String>(), files())
        assertEquals(emptyList<StatusNote>(), notes())
    }

    @Test
    fun theNotificationOfAnUpdateIsTakenBackOnceTheAppHasIt() {
        run { check() }

        installedVersion = "1.1.0"
        installedCode = 10100
        run { check() }

        assertEquals(listOf(AlertKind.UpdateAvailable to "1.1.0"), cleared.distinct())
        assertEquals(emptyList<StatusNote>(), notes())
    }

    @Test
    fun theNotificationOfAReleaseThatIsReplacedOrWithdrawnIsTakenBack() {
        run { check() }
        run { check(force = true) }
        assertEquals(emptyList<Pair<AlertKind, String>>(), cleared)

        published = catalog("1.2.0")
        run { check(force = true) }
        assertEquals(listOf(AlertKind.UpdateAvailable to "1.1.0"), cleared)

        published = AgentReleaseCatalog(null, null, null, emptyList(), null)
        run { check(force = true) }
        assertEquals(AlertKind.UpdateAvailable to "1.2.0", cleared.last())
    }

    @Test
    fun aCorrectUpdateIsDownloadedVerifiedAndHandedToTheInstaller() {
        val status = downloaded()
        assertTrue(status.downloaded)
        assertArrayEquals(APK_BYTES, apk.takeIf(File::exists)?.readBytes())

        val outcome = install().getOrNull()

        assertEquals(InstallOutcome.Launched, outcome)
        assertEquals(listOf(LocalFile(apk.path)), installer.launched)
    }

    @Test
    fun anApkSignedWithAnotherKeyIsDeletedAndLoggedAndTheInstallerIsNotLaunched() {
        http.server.fallback = rangeServer(APK_BYTES)
        apkSays(ApkInspection(PACKAGE, 10100, 29, setOf("b2".repeat(32))))
        run { check() }

        val failure = runCatching { run { download() } }.exceptionOrNull()

        assertEquals("update_signature_mismatch", (failure as? UpdateException)?.failure?.code)
        assertEquals(emptyList<String>(), files())
        assertEquals(UpdateFailure.Signature, run { status() }.failure)
        assertTrue(log.toString(), log.any { "signature" in it })
        assertEquals(InstallOutcome.NotDownloaded, install().getOrNull())
        assertEquals(emptyList<LocalFile>(), installer.launched)
    }

    @Test
    fun aCorruptDownloadIsAHashMismatchAndIsNotInspected() {
        http.server.fallback = { bytesResponse(ByteArray(APK_BYTES.size)) }
        run { check() }

        val failure = runCatching { run { download() } }.exceptionOrNull()

        assertEquals("update_hash_mismatch", (failure as? UpdateException)?.failure?.code)
        assertEquals(emptyList<String>(), files())
        assertEquals(UpdateFailure.Integrity, run { status() }.failure)
    }

    @Test
    fun theSameVersionCodeInTheApkIsRejected() {
        http.server.fallback = rangeServer(APK_BYTES)
        apkSays(ApkInspection(PACKAGE, 10000, 29, own))
        run { check() }

        val failure = runCatching { run { download() } }.exceptionOrNull()

        assertEquals(UpdateFailure.VersionCode, (failure as? UpdateException)?.failure)
        assertEquals(emptyList<String>(), files())
    }

    @Test
    fun aFileThatIsNotAnApkIsRejected() {
        http.server.fallback = rangeServer(APK_BYTES)
        run { check() }

        val failure = runCatching { run { download() } }.exceptionOrNull()

        assertEquals(UpdateFailure.Unreadable, (failure as? UpdateException)?.failure)
        assertEquals(emptyList<String>(), files())
    }

    @Test
    fun aFileChangedAfterTheDownloadIsNotConfirmedNorInstalled() {
        downloaded()
        apk.takeIf(File::exists)?.writeBytes(ByteArray(APK_BYTES.size))
        var asked = false

        val failure = install(onAsked = { asked = true }).exceptionOrNull()

        assertEquals(UpdateFailure.Integrity, (failure as? UpdateException)?.failure)
        assertEquals(false, asked)
        assertEquals(emptyList<LocalFile>(), installer.launched)
        assertEquals(emptyList<String>(), files())
    }

    @Test
    fun aFileChangedWhileTheUserConfirmsIsNotInstalled() {
        downloaded()

        val failure = install(onAsked = { apk.writeBytes(ByteArray(APK_BYTES.size)) }).exceptionOrNull()

        assertEquals(UpdateFailure.Integrity, (failure as? UpdateException)?.failure)
        assertEquals(emptyList<LocalFile>(), installer.launched)
    }

    @Test
    fun theApkIsVerifiedAgainAtInstallTime() {
        downloaded()
        apkSays(ApkInspection(PACKAGE, 10100, 29, setOf("b2".repeat(32))))

        val failure = install().exceptionOrNull()

        assertEquals(UpdateFailure.Signature, (failure as? UpdateException)?.failure)
        assertEquals(emptyList<LocalFile>(), installer.launched)
        assertEquals(emptyList<String>(), files())
    }

    @Test
    fun whatTheInstallerFindsChangedIsAnIntegrityFailure() {
        downloaded()
        installer.contentOf = { hashOf(ByteArray(3)) }

        val failure = install().exceptionOrNull()

        assertEquals(UpdateFailure.Integrity, (failure as? UpdateException)?.failure)
        assertEquals(emptyList<String>(), files())
    }

    @Test
    fun cancellingTheConfirmationInstallsNothingAndKeepsTheFile() {
        downloaded()

        assertEquals(InstallOutcome.Cancelled, install(confirm = false).getOrNull())
        assertEquals(emptyList<LocalFile>(), installer.launched)
        assertEquals(listOf(apk.name), files())
    }

    @Test
    fun withoutPermissionForUnknownSourcesNothingIsInstalledAndTheFileIsKept() {
        downloaded()
        installer.unknownSourcesAllowed = false

        assertEquals(InstallOutcome.UnknownSourcesNotAllowed, install().getOrNull())
        assertEquals(listOf(apk.name), files())
        assertNull(run { status() }.failure)

        installer.unknownSourcesAllowed = true
        assertEquals(InstallOutcome.Launched, install().getOrNull())
    }

    @Test
    fun afterTheUpdateTheOldApkAndTheNoteAreGone() {
        downloaded()
        installedVersion = "1.1.0"
        installedCode = 10100

        run { cleanUp() }

        assertEquals(emptyList<String>(), files())
        assertEquals(emptyList<StatusNote>(), notes())
        assertNull(run { status() }.available)
    }

    @Test
    fun cleaningUpKeepsOnlyTheFilesOfTheCurrentOffer() {
        downloaded()
        directory.mkdirs()
        File(directory, "${"0".repeat(64)}.apk").writeText("old")
        File(directory, "${"0".repeat(64)}.part").writeText("old")

        run { cleanUp() }

        assertEquals(listOf(apk.name), files())
    }

    @Test
    fun aRejectedProtocolAsksToUpdateOnce() {
        runBlocking { store.transaction { putStatusNote(StatusNote("protocolUnsupported", Severity.Error, "{}", clock.wallNow())) } }

        run { check() }
        run { check(force = true) }

        assertEquals(1, alerts.count { it.kind == AlertKind.ProtocolUnsupported })
        assertEquals(2, catalogRequests)
    }

    @Test
    fun aForcedCheckSaysThatTheCatalogCannotBeRead() {
        val broken = UpdateManager(
            PACKAGE, environment, store, installer, ApkDownloader({ http.channel }), notifier, clock,
            { throw IOException("down") },
        )

        val failure = runCatching { runBlocking { broken.check(force = true) } }.exceptionOrNull()

        assertEquals(UpdateFailure.Network, (failure as? UpdateException)?.failure)
    }

    @Test
    fun anOfferThatChangesWhileTheUserConfirmsIsNotInstalled() {
        downloaded()

        val outcome = install(
            onAsked = {
                published = catalog("1.2.0")
                run { check(force = true) }
            },
        ).getOrNull()

        assertEquals(InstallOutcome.NotDownloaded, outcome)
        assertEquals(emptyList<LocalFile>(), installer.launched)
    }

    @Test
    fun aFullDiskWhileHandingOverIsSaidAndLeavesNothing() {
        downloaded()
        installer.contentOf = { throw IOException("No space left on device") }

        val failure = install().exceptionOrNull()

        assertEquals(UpdateFailure.DiskFull, (failure as? UpdateException)?.failure)
        assertEquals(emptyList<String>(), files())
    }

    @Test
    fun withoutALinkedDeviceNothingIsOffered() {
        published = null

        val status = run { check() }

        assertNull(status.available)
        assertEquals("1.0.0", status.installedVersion)
        assertEquals(emptyList<EngineAlert>(), alerts)
    }
}
