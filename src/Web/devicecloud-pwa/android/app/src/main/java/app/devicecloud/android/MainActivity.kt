package app.devicecloud.android

import android.os.Bundle
import app.devicecloud.backup.bridge.AuthorizationWebView
import app.devicecloud.backup.bridge.DeviceCloudBackupPlugin
import app.devicecloud.backup.bridge.LaunchPolicy
import app.devicecloud.backup.bridge.LockedSystemBarsPlugin
import app.devicecloud.backup.bridge.LockedWebViewPlugin
import app.devicecloud.backup.bridge.WebViewBasePath
import app.devicecloud.backup.bridge.WebViewNotice
import com.getcapacitor.BridgeActivity

class MainActivity : BridgeActivity() {
    private var duplicate = false
    private var webViewTooOld = false

    override fun onCreate(savedInstanceState: Bundle?) {
        duplicate = LaunchPolicy.isDuplicate(isTaskRoot, intent)
        WebViewBasePath.clear(this)
        AuthorizationWebView.removeLeftovers(this)
        registerPlugin(DeviceCloudBackupPlugin::class.java)
        registerPlugin(LockedWebViewPlugin::class.java)
        registerPlugin(LockedSystemBarsPlugin::class.java)
        // Before super.onCreate, which calls load().
        val problem = WebViewNotice.current()
        webViewTooOld = problem != null
        super.onCreate(savedInstanceState)
        if (problem != null) setContentView(WebViewNotice.view(this, problem))
        // What is under this one stays as it was, the sign-in included.
        if (duplicate) finish()
    }

    override fun load() {
        // Without a Bridge: a second one would load the app again, and a WebView too old for the app
        // would leave it blank.
        if (duplicate || webViewTooOld) return
        super.load()
        // Capacitor has already started the first load with its own client: start it again with ours.
        val webView = bridge.webView
        webView.stopLoading()
        webView.settings.setSupportMultipleWindows(false)
        bridge.setWebViewClient(ShellWebViewClient(bridge))
        webView.loadUrl(bridge.appUrl)
    }
}
