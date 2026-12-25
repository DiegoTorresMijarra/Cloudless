package app.devicecloud.backup.bridge

import app.devicecloud.engine.platform.fakes.InMemoryEngineStateStore
import com.getcapacitor.JSObject
import com.getcapacitor.PluginMethod
import com.getcapacitor.annotation.CapacitorPlugin
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

@RunWith(RobolectricTestRunner::class)
class DeviceCloudBackupPluginTest {
    private var supported = true
    private var asked = 0
    private val plugin = DeviceCloudBackupPlugin().apply {
        shell = ShellHost(
            { supported },
            ShellConfigurator(InMemoryEngineStateStore(), { null }, { true }, { asked++; true }, false),
            "0.1.0",
            1L,
            CoroutineScope(Dispatchers.Unconfined),
        )
    }

    private fun configure(url: String) = RecordingCall(JSObject().put("url", url)).also(plugin::configureServer)

    private fun shellConfig() = RecordingCall().also(plugin::getShellConfig)

    @Test
    fun isRegisteredAsDeviceCloudBackup() {
        val annotation = DeviceCloudBackupPlugin::class.java.getAnnotation(CapacitorPlugin::class.java)

        assertEquals("DeviceCloudBackup", annotation?.name)
    }

    @Test
    fun reportsAnAppThatIsNotConfigured() {
        val result = shellConfig().resolved

        assertEquals(
            listOf(false, "[]", "0.1.0", 1),
            listOf(
                result?.opt("configured"),
                result?.opt("serverUrls")?.toString(),
                result?.opt("appVersion"),
                result?.opt("versionCode"),
            ),
        )
    }

    @Test
    fun reportsTheConfiguredServerAfterConfiguringIt() {
        val call = configure("https://nas.local:8443")

        assertEquals(1 to null, call.ended to call.code)
        val result = shellConfig().resolved
        assertEquals(true, result?.opt("configured"))
        assertEquals("""["https:\/\/nas.local:8443"]""", result?.opt("serverUrls")?.toString())
    }

    @Test
    fun rejectsWithTheCodeOfTheFailure() = assertEquals("invalid_server_url", configure("http://nas.local").code)

    @Test
    fun refusesEverythingWithoutWebMessageListener() {
        supported = false

        assertEquals("bridge_unsupported", configure("https://nas.local:8443").code)
        assertEquals("bridge_unsupported", shellConfig().code)
        assertEquals(0, asked)
    }

    @Test
    fun exposesItsMethodsToCapacitor() = assertEquals(
        setOf("getShellConfig", "configureServer"),
        DeviceCloudBackupPlugin::class.java.declaredMethods
            .filter { it.isAnnotationPresent(PluginMethod::class.java) }
            .map { it.name }
            .toSet(),
    )
}
