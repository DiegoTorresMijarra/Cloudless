package app.devicecloud.android

import android.os.Bundle
import app.devicecloud.backup.bridge.DeviceCloudBackupPlugin
import com.getcapacitor.BridgeActivity

class MainActivity : BridgeActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        // Local plugin: Capacitor only discovers npm packages by itself.
        registerPlugin(DeviceCloudBackupPlugin::class.java)
        super.onCreate(savedInstanceState)
    }
}
