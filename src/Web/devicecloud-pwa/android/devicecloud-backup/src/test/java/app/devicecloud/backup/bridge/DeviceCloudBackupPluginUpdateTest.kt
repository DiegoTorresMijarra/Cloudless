package app.devicecloud.backup.bridge

import app.devicecloud.engine.platform.AlertKind
import app.devicecloud.engine.platform.AppEnvironment
import app.devicecloud.engine.platform.EngineAlert
import app.devicecloud.engine.platform.EnginePaths
import app.devicecloud.engine.platform.Notifier
import app.devicecloud.engine.platform.fakes.FakeEngineClock
import app.devicecloud.engine.platform.fakes.FakeUpdateInstaller
import app.devicecloud.engine.platform.fakes.InMemoryEngineStateStore
import app.devicecloud.engine.update.ApkDownloader
import app.devicecloud.engine.update.UpdateException
import app.devicecloud.engine.update.UpdateFailure
import app.devicecloud.engine.update.UpdateManager
import app.devicecloud.engine.update.UpdateOffer
import java.io.IOException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

/** The update methods of the plugin; what they answer is tested with [UpdateBridge]. */
@RunWith(RobolectricTestRunner::class)
class DeviceCloudBackupPluginUpdateTest {
    @get:Rule val temporary = TemporaryFolder()

    private var catalogAsked = 0
    private var catalogFails = false

    private val environment = object : AppEnvironment {
        override val appVersion = "1.0.0"
        override val versionCode = 10000L
        override val abi = "arm64"
        override val sdkInt = 33
        override val paths by lazy { EnginePaths(temporary.root.path) }
        override val processBootId = "boot"
        override val legacyExternalStorage = false
    }

    private val updateBridge by lazy {
        val manager = UpdateManager(
            "app.devicecloud.android",
            environment,
            InMemoryEngineStateStore(),
            FakeUpdateInstaller(setOf("a1".repeat(32))),
            ApkDownloader({ throw UpdateException(UpdateFailure.Network, "no server") }),
            object : Notifier {
                override fun alert(alert: EngineAlert) = Unit
                override fun clear(kind: AlertKind, key: String) = Unit
            },
            FakeEngineClock(),
            {
                catalogAsked++
                if (catalogFails) throw IOException("down")
                null
            },
        )
        UpdateBridge(
            manager,
            object : UpdateDialogs {
                override suspend fun confirmInstall(offer: UpdateOffer) = false
                override suspend fun explainUnknownSources() = Unit
            },
        )
    }

    private val plugin = DeviceCloudBackupPlugin().apply {
        shell = ShellHost(
            { true },
            ShellConfigurator(InMemoryEngineStateStore(), { null }, { true }, { true }, false),
            "1.0.0",
            10000L,
            CoroutineScope(Dispatchers.Unconfined),
            updates = { updateBridge },
        )
    }

    private fun answered(method: (RecordingCall) -> Unit) = RecordingCall().also(method)

    @Test
    fun openingTheShellLooksForAnUpdate() {
        plugin.load()

        assertEquals(1, catalogAsked)
    }

    @Test
    fun theThreeUpdateMethodsAnswerTheStatus() {
        val calls = listOf(plugin::checkForUpdate, plugin::downloadUpdate, plugin::installUpdate).map { answered(it) }

        assertEquals(
            List(3) { "1.0.0" to 1 },
            calls.map { it.resolved?.optString("installedVersion") to it.ended },
        )
    }

    @Test
    fun aFailureReachesThePwaWithItsCode() {
        catalogFails = true

        assertEquals("network", answered(plugin::checkForUpdate).code)
    }
}
