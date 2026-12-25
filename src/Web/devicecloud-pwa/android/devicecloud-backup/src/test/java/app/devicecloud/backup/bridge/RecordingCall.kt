package app.devicecloud.backup.bridge

import com.getcapacitor.JSObject
import com.getcapacitor.PluginCall

/** A call of the bridge that records how it ended. */
class RecordingCall(data: JSObject = JSObject()) : PluginCall(null, "DeviceCloudBackup", "1", "test", data) {
    var resolved: JSObject? = null
    var code: String? = null
    var ended = 0
    var notImplemented = false

    override fun resolve(data: JSObject) {
        ended++
        resolved = data
    }

    override fun resolve() {
        ended++
        resolved = JSObject()
    }

    override fun reject(msg: String, code: String) {
        ended++
        this.code = code
    }

    override fun unimplemented() {
        ended++
        notImplemented = true
    }
}
