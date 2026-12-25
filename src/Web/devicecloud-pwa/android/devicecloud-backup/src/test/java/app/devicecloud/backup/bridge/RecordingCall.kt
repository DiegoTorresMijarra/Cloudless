package app.devicecloud.backup.bridge

import com.getcapacitor.JSObject
import com.getcapacitor.PluginCall

/** A call of the bridge that records how it ended. */
class RecordingCall(data: JSObject = JSObject()) : PluginCall(null, "DeviceCloudBackup", "1", "test", data) {
    var resolved: JSObject? = null
    var code: String? = null
    var ended = 0
    var notImplemented = false
    var errorData: JSObject? = null
    private val done = java.util.concurrent.CountDownLatch(1)

    fun await() = apply { check(done.await(20, java.util.concurrent.TimeUnit.SECONDS)) { "The call never ended." } }

    override fun resolve(data: JSObject) {
        ended++
        done.countDown()
        resolved = data
    }

    override fun resolve() {
        ended++
        done.countDown()
        resolved = JSObject()
    }

    override fun reject(msg: String, code: String) {
        ended++
        done.countDown()
        this.code = code
    }

    override fun reject(msg: String, code: String?, data: JSObject) {
        ended++
        done.countDown()
        this.code = code
        errorData = data
    }

    override fun unimplemented() {
        ended++
        done.countDown()
        notImplemented = true
    }
}
