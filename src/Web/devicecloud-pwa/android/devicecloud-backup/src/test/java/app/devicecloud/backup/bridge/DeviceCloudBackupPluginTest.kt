package app.devicecloud.backup.bridge

import com.getcapacitor.annotation.CapacitorPlugin
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

@RunWith(RobolectricTestRunner::class)
class DeviceCloudBackupPluginTest {
    @Test
    fun isRegisteredAsDeviceCloudBackup() {
        val annotation = DeviceCloudBackupPlugin::class.java.getAnnotation(CapacitorPlugin::class.java)

        assertEquals("DeviceCloudBackup", annotation?.name)
    }
}
