package app.devicecloud.backup.bridge

import com.getcapacitor.PluginCall
import com.getcapacitor.PluginMethod
import com.getcapacitor.annotation.CapacitorPlugin
import com.getcapacitor.plugin.SystemBars
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

@RunWith(RobolectricTestRunner::class)
class LockedSystemBarsPluginTest {
    private val names = setOf("setStyle", "show", "hide", "setAnimation")

    private fun methods(type: Class<*>) = type.declaredMethods
        .filter { it.isAnnotationPresent(PluginMethod::class.java) }
        .map { it.name }
        .toSet()

    @Test
    fun takesTheNameOfCapacitorsPluginSoItReplacesIt() {
        // Capacitor names a plugin after its class when the annotation gives no name.
        fun name(type: Class<*>) =
            type.getAnnotation(CapacitorPlugin::class.java)?.name.orEmpty().ifEmpty { type.simpleName }

        assertEquals(name(SystemBars::class.java), name(LockedSystemBarsPlugin::class.java))
    }

    @Test
    fun coversEveryMethodOfCapacitorsPlugin() =
        assertEquals(names to methods(SystemBars::class.java), methods(LockedSystemBarsPlugin::class.java) to names)

    @Test
    fun answersUnimplemented() {
        val plugin = LockedSystemBarsPlugin()
        val calls = names.sorted().map { name ->
            val call = RecordingCall()
            plugin.javaClass.declaredMethods.firstOrNull { it.name == name }?.invoke(plugin, call as PluginCall)
            call
        }

        assertEquals(List(4) { true }, calls.map { it.notImplemented })
    }
}
