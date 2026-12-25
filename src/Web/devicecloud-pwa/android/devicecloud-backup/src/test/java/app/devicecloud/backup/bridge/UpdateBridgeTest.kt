package app.devicecloud.backup.bridge

import app.devicecloud.engine.platform.AlertKind
import app.devicecloud.engine.platform.ApkInspection
import app.devicecloud.engine.platform.AppEnvironment
import app.devicecloud.engine.platform.EngineAlert
import app.devicecloud.engine.platform.EnginePaths
import app.devicecloud.engine.platform.LocalFile
import app.devicecloud.engine.platform.Notifier
import app.devicecloud.engine.platform.fakes.FakeEngineClock
import app.devicecloud.engine.platform.fakes.FakeUpdateInstaller
import app.devicecloud.engine.platform.fakes.InMemoryEngineStateStore
import app.devicecloud.engine.protocol.v1.AgentPackage
import app.devicecloud.engine.protocol.v1.AgentReleaseCatalog
import app.devicecloud.engine.protocol.v1.ContentHash
import app.devicecloud.engine.update.ApkDownloader
import app.devicecloud.engine.update.UpdateException
import app.devicecloud.engine.update.UpdateFailure
import app.devicecloud.engine.update.UpdateManager
import app.devicecloud.engine.update.UpdateOffer
import com.getcapacitor.JSObject
import java.io.File
import java.io.IOException
import java.security.MessageDigest
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

/** The app of these tests is 1.0.0 and the catalog publishes 1.1.0, whose file is already on disk. */
@RunWith(RobolectricTestRunner::class)
class UpdateBridgeTest {
    @get:Rule val temporary = TemporaryFolder()

    private val own = setOf("a1".repeat(32))
    private val bytes = ByteArray(1024) { it.toByte() }
    private val sha = ContentHash.parse(
        "sha256:" + MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) },
    )
    private val offer = UpdateOffer("1.1.0", 10100, "devicecloud-1.1.0.apk", bytes.size.toLong(), sha)
    private var room = Long.MAX_VALUE
    private var catalogFails = false
    private var notifierFails = false
    private var accepts = true
    private val asked = mutableListOf<String>()
    private val installer = FakeUpdateInstaller(own).apply { unknownSourcesAllowed = true }

    private val environment = object : AppEnvironment {
        override val appVersion = "1.0.0"
        override val versionCode = 10000L
        override val abi = "arm64"
        override val sdkInt = 33
        override val paths by lazy { EnginePaths(temporary.root.path) }
        override val processBootId = "boot"
        override val legacyExternalStorage = false
    }

    private val manager by lazy {
        UpdateManager(
            "app.devicecloud.android",
            environment,
            InMemoryEngineStateStore(),
            installer,
            ApkDownloader({ throw UpdateException(UpdateFailure.Network, "no server") }, { room }),
            object : Notifier {
                override fun alert(alert: EngineAlert) {
                    if (notifierFails) throw SecurityException("no notifications")
                }

                override fun clear(kind: AlertKind, key: String) = Unit
            },
            FakeEngineClock(),
            {
                if (catalogFails) throw IOException("down")
                AgentReleaseCatalog(
                    offer.version, null, null,
                    listOf(
                        AgentPackage(
                            "devicecloud-android", "android", "universal", "apk", offer.fileName, offer.size,
                            offer.sha256, "/d", "/s", offer.versionCode, 29, "FF:FF",
                        ),
                    ),
                    null,
                )
            },
        )
    }

    private val bridge by lazy {
        UpdateBridge(
            manager,
            object : UpdateDialogs {
                override suspend fun confirmInstall(offer: UpdateOffer): Boolean {
                    asked += "confirm ${offer.version}"
                    return accepts
                }

                override suspend fun explainUnknownSources() {
                    asked += "unknown sources"
                }
            },
        )
    }

    private val file get() = ApkDownloader.apkFile(offer, File(environment.paths.updatesDirectory))

    /** As a previous download left it; the check removes what is not of the offer. */
    private fun onDisk(certificates: Set<String> = own) {
        file.parentFile?.mkdirs()
        file.writeBytes(bytes)
        installer.register(LocalFile(file.path), ApkInspection("app.devicecloud.android", 10100, 29, certificates))
    }

    private fun run(action: suspend UpdateBridge.() -> JSObject): Pair<JSObject?, String?> = runBlocking {
        try {
            bridge.action() to null
        } catch (refused: BridgeError) {
            null to refused.code
        }
    }

    private fun checked() = run { check() }

    @Test
    fun checkingSaysWhatIsInstalledAndWhatIsNew() {
        val status = checked().first

        assertEquals(
            listOf("1.0.0", "1.1.0", 1024, false, false),
            listOf(
                status?.opt("installedVersion"),
                status?.optJSONObject("available")?.opt("version"),
                status?.optJSONObject("available")?.opt("sizeBytes"),
                status?.opt("downloaded"),
                status?.has("failure"),
            ),
        )
    }

    @Test
    fun aCatalogThatCannotBeReadIsANetworkError() {
        catalogFails = true

        assertEquals("network", checked().second)
    }

    @Test
    fun downloadingAVerifiedApkSaysItIsReady() {
        checked()
        onDisk()

        assertEquals(true, run { download() }.first?.opt("downloaded"))
    }

    @Test
    fun anApkOfAnotherKeyIsRejectedWithItsCode() {
        checked()
        onDisk(setOf("b2".repeat(32)))

        assertEquals("update_signature_mismatch", run { download() }.second)
        assertEquals(false, file.exists())
    }

    /** The code alone does not tell a web page which text to show (issue 0251). */
    @Test
    fun aRejectionWithACodeSaysWhyInItsData() {
        fun reason(action: suspend UpdateBridge.() -> JSObject) = runBlocking {
            try {
                bridge.action()
                null
            } catch (refused: BridgeError) {
                refused.data?.optString("failure")
            }
        }
        checked()
        onDisk(setOf("b2".repeat(32)))
        val otherKey = reason { download() }
        catalogFails = true

        assertEquals(listOf("signature", "network"), listOf(otherKey, reason { check() }))
    }

    @Test
    fun aFullDiskIsSaidInTheStatusBecauseItHasNoCode() {
        checked()
        room = 0

        val (status, code) = run { download() }

        assertNull(code)
        assertEquals("disk_full", status?.opt("failure"))
    }

    @Test
    fun installingAsksFirstAndHandsTheFileOver() {
        checked()
        onDisk()

        val (status, code) = run { install() }

        assertNull(code)
        assertEquals("1.1.0", status?.optJSONObject("available")?.opt("version"))
        assertEquals(listOf("confirm 1.1.0"), asked)
        assertEquals(listOf(LocalFile(file.path)), installer.launched)
    }

    @Test
    fun sayingNoToTheConfirmationCancels() {
        checked()
        onDisk()
        accepts = false

        assertEquals("cancelled_by_user", run { install() }.second)
        assertEquals(emptyList<LocalFile>(), installer.launched)
    }

    @Test
    fun withoutThePermissionForUnknownSourcesItIsExplainedAndTheFileStays() {
        checked()
        onDisk()
        installer.unknownSourcesAllowed = false

        assertEquals("unknown_sources_not_allowed", run { install() }.second)
        assertEquals(listOf("confirm 1.1.0", "unknown sources"), asked)
        assertEquals(true, file.exists())
    }

    @Test
    fun installingWithoutADownloadOnlySaysSo() {
        checked()

        val (status, code) = run { install() }

        assertNull(code)
        assertEquals(false, status?.opt("downloaded"))
        assertEquals(emptyList<String>(), asked)
    }

    @Test
    fun theCheckNobodyAskedForDoesNotFail() {
        notifierFails = true
        val logged = mutableListOf<String>()
        val quiet = UpdateBridge(manager, NativeUpdateDialogs { null }, { message, _ -> logged += message })

        val result = runCatching { runBlocking { quiet.checkQuietly() } }

        assertEquals(listOf(true, 1), listOf(result.isSuccess, logged.size))
    }
}
