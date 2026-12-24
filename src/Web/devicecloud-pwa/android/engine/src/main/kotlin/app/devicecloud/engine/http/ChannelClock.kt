package app.devicecloud.engine.http

import java.io.IOException
import java.io.InterruptedIOException
import java.time.Instant
import kotlin.time.Duration
import kotlin.time.Duration.Companion.milliseconds
import kotlin.time.Duration.Companion.nanoseconds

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
    // Slices so that a cancelled call does not stay asleep for minutes.
    private val slice = 100.milliseconds

    override fun elapsed(): Duration = System.nanoTime().nanoseconds

    override fun now(): Instant = Instant.now()

    override fun sleep(duration: Duration, isCancelled: () -> Boolean) {
        val end = elapsed() + duration
        while (true) {
            if (isCancelled()) throw IOException("Canceled")
            val left = end - elapsed()
            if (left <= Duration.ZERO) return
            try {
                Thread.sleep(minOf(left, slice).inWholeMilliseconds.coerceAtLeast(1))
            } catch (e: InterruptedException) {
                Thread.currentThread().interrupt()
                throw InterruptedIOException("Interrupted")
            }
        }
    }
}
