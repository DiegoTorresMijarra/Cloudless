package app.devicecloud.engine.platform.fakes

import app.devicecloud.engine.platform.EngineClock
import java.time.Duration
import java.time.Instant

/** A clock that only moves when told. */
class FakeEngineClock(start: Instant = Instant.parse("2026-01-01T00:00:00Z")) : EngineClock {
    private var wall = start
    private var elapsed = Duration.ZERO

    override fun wallNow(): Instant = wall

    override fun elapsedRealtime(): Duration = elapsed

    /** Time passes: both clocks move. */
    fun advance(by: Duration) {
        require(!by.isNegative) { "Time does not go back; use setWall" }
        wall = wall.plus(by)
        elapsed = elapsed.plus(by)
    }

    /** Somebody changes the time of the device: the monotonic clock does not move. */
    fun setWall(now: Instant) {
        wall = now
    }
}
