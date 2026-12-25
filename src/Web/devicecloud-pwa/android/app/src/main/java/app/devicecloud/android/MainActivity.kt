package app.devicecloud.android

import android.os.Bundle
import app.devicecloud.backup.bridge.DeviceCloudBackupPlugin
import app.devicecloud.backup.bridge.LockedSystemBarsPlugin
import app.devicecloud.backup.bridge.LockedWebViewPlugin
import app.devicecloud.backup.bridge.WebViewBasePath
import com.getcapacitor.BridgeActivity

class MainActivity : BridgeActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        WebViewBasePath.clear(this)
        registerPlugin(DeviceCloudBackupPlugin::class.java)
        registerPlugin(LockedWebViewPlugin::class.java)
        registerPlugin(LockedSystemBarsPlugin::class.java)
        super.onCreate(savedInstanceState)
    }

    override fun load() {
        super.load()
        // Capacitor has already started the first load with its own client: start it again with ours.
        val webView = bridge.webView
        webView.stopLoading()
        webView.settings.setSupportMultipleWindows(false)
        bridge.setWebViewClient(ShellWebViewClient(bridge))
        webView.loadUrl(bridge.appUrl)
    }
}
