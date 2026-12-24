package app.devicecloud.backup.bridge

import com.getcapacitor.Plugin
import com.getcapacitor.annotation.CapacitorPlugin

/** Bridge between the PWA and the engine (app-android.md §2.1). Methods arrive with later issues. */
@CapacitorPlugin(name = "DeviceCloudBackup")
class DeviceCloudBackupPlugin : Plugin()
