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
        resolved = data
        done.countDown()
    }

    override fun resolve() {
        ended++
        resolved = JSObject()
        done.countDown()
    }

    /** What the plugin answers to an error it did not expect. */
    override fun reject(msg: String) {
        ended++
        code = msg
        done.countDown()
    }

    override fun reject(msg: String, code: String) {
        ended++
        this.code = code
        done.countDown()
    }

    override fun reject(msg: String, code: String?, data: JSObject) {
        ended++
        this.code = code
        errorData = data
        done.countDown()
    }

    override fun unimplemented() {
        ended++
        notImplemented = true
        done.countDown()
    }
}
