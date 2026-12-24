package app.devicecloud.engine.http

import java.time.Instant
import kotlin.time.Duration

/** The time the channel needs; tests replace it so that no wait is real. */
interface ChannelClock {
    /** Monotonic time from an arbitrary origin. */
    fun elapsed(): Duration

    /** Wall clock, only to read a `Retry-After` date. */
    fun now(): Instant

    /** Blocks the calling thread; throws an `IOException` as soon as [isCancelled] answers true. */
    fun sleep(duration: Duration, isCancelled: () -> Boolean)
}

object SystemChannelClock : ChannelClock {
    override fun elapsed(): Duration = TODO()

    override fun now(): Instant = TODO()

    override fun sleep(duration: Duration, isCancelled: () -> Boolean): Unit = TODO()
}
