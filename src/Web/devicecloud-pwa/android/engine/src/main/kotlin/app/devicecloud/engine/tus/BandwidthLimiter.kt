package app.devicecloud.engine.tus

import app.devicecloud.engine.http.ChannelClock
import app.devicecloud.engine.http.SystemChannelClock
import kotlin.time.Duration
import kotlin.time.Duration.Companion.seconds
import kotlin.time.DurationUnit

/** The upload limit of the Device, shared by every upload; null means no limit. */
class BandwidthLimiter(bytesPerSecond: Long? = null, private val clock: ChannelClock = SystemChannelClock) {
    /** Bytes that may be sent now; negative while earlier ones are still being waited for. */
    private var available = 0.0
    private var last = Duration.ZERO

    @Volatile
    var bytesPerSecond: Long? = null
        private set

    init {
        setRate(bytesPerSecond)
    }

    /** A new limit starts with one second of it available. */
    @Synchronized
    fun setRate(bytesPerSecond: Long?) {
        require(bytesPerSecond == null || bytesPerSecond > 0) { "The limit must be positive." }
        this.bytesPerSecond = bytesPerSecond
        available = bytesPerSecond?.toDouble() ?: 0.0
        last = clock.elapsed()
    }

    /** Waits until [bytes] may be sent; throws an `IOException` as soon as [isCancelled] answers true. */
    fun acquire(bytes: Int, isCancelled: () -> Boolean) {
        val wait = reserve(bytes)
        if (wait > Duration.ZERO) clock.sleep(wait, isCancelled)
    }

    @Synchronized
    private fun reserve(bytes: Int): Duration {
        val rate = bytesPerSecond?.toDouble() ?: return Duration.ZERO
        val now = clock.elapsed()
        available = minOf(rate, available + (now - last).toDouble(DurationUnit.SECONDS) * rate) - bytes
        last = now
        return if (available >= 0) Duration.ZERO else (-available / rate).seconds
    }
}
