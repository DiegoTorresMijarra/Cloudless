package app.devicecloud.engine.tus

import app.devicecloud.engine.http.ChannelClock
import app.devicecloud.engine.http.SystemChannelClock

/** The upload limit of the Device, shared by every upload; null means no limit. */
class BandwidthLimiter(bytesPerSecond: Long? = null, private val clock: ChannelClock = SystemChannelClock) {
    var bytesPerSecond: Long? = bytesPerSecond
        private set

    fun setRate(bytesPerSecond: Long?): Unit = TODO()

    /** Waits until [bytes] may be sent; throws an `IOException` as soon as [isCancelled] answers true. */
    fun acquire(bytes: Int, isCancelled: () -> Boolean): Unit = TODO()
}
