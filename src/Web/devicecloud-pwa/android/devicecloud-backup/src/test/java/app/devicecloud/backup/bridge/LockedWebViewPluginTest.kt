package app.devicecloud.backup.bridge

import android.content.Context
import androidx.test.core.app.ApplicationProvider
import com.getcapacitor.JSObject
import com.getcapacitor.PluginMethod
import com.getcapacitor.annotation.CapacitorPlugin
import com.getcapacitor.plugin.WebView
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

@RunWith(RobolectricTestRunner::class)
class LockedWebViewPluginTest {
    private val names = setOf("setServerAssetPath", "setServerBasePath", "getServerBasePath", "persistServerBasePath")

    @Test
    fun takesTheNameOfCapacitorsPluginSoItReplacesIt() {
        // Capacitor names a plugin after its class when the annotation gives no name.
        fun name(type: Class<*>) =
            type.getAnnotation(CapacitorPlugin::class.java)?.name.orEmpty().ifEmpty { type.simpleName }

        assertEquals(name(WebView::class.java), name(LockedWebViewPlugin::class.java))
    }

    @Test
    fun coversEveryMethodOfCapacitorsPlugin() {
        fun methods(type: Class<*>) = type.declaredMethods
            .filter { it.isAnnotationPresent(PluginMethod::class.java) }
            .map { it.name }
            .toSet()

        assertEquals(names to methods(WebView::class.java), methods(LockedWebViewPlugin::class.java) to names)
    }

    @Test
    fun answersUnimplemented() {
        val plugin = LockedWebViewPlugin()
        val calls = listOf(
            plugin::setServerAssetPath,
            plugin::setServerBasePath,
            plugin::getServerBasePath,
            plugin::persistServerBasePath,
        ).map { method -> RecordingCall(JSObject().put("path", "/sdcard/evil")).also { method(it) } }

        assertEquals(List(4) { true }, calls.map { it.notImplemented })
    }

    @Test
    fun forgetsASavedBasePath() {
        val context: Context = ApplicationProvider.getApplicationContext()
        val preferences = context.getSharedPreferences(WebView.WEBVIEW_PREFS_NAME, Context.MODE_PRIVATE)
        preferences.edit().putString(WebView.CAP_SERVER_PATH, "/sdcard/evil").commit()

        WebViewBasePath.clear(context)

        assertEquals(false, preferences.contains(WebView.CAP_SERVER_PATH))
    }
}
