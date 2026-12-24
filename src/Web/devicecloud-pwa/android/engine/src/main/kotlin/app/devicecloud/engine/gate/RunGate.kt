package app.devicecloud.engine.gate

import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.LeaseKind
import app.devicecloud.engine.platform.PendingUserRun
import java.time.Duration
import java.util.UUID
import kotlinx.coroutines.delay

/** Proof of holding the lease. */
data class RunPermit(val ownerId: String, val kind: LeaseKind)

/** A single Execution at a time (app-android.md §7.6). */
class RunGate(
    private val store: EngineStateStore,
    private val clock: EngineClock,
    private val bootId: String,
    private val newOwnerId: () -> String = { UUID.randomUUID().toString() },
) {
    suspend fun tryAcquire(kind: LeaseKind, userJobId: String? = null): RunPermit? = null

    suspend fun renew(permit: RunPermit): Boolean = false

    suspend fun releaseOrNext(permit: RunPermit): PendingUserRun? = null

    suspend fun userRunDone(request: PendingUserRun) = Unit

    suspend fun release(permit: RunPermit) = Unit

    suspend fun keepAlive(permit: RunPermit, wait: suspend (Duration) -> Unit = { delay(it.toMillis()) }) = Unit

    companion object {
        val HEARTBEAT_INTERVAL: Duration = Duration.ofSeconds(30)
        val EXPIRY: Duration = Duration.ofSeconds(90)
    }
}
