package app.devicecloud.engine.gate

import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.LeaseKind
import app.devicecloud.engine.platform.PendingUserRun
import app.devicecloud.engine.platform.RunLease
import app.devicecloud.engine.platform.StateTransaction
import java.time.Duration
import java.util.UUID
import kotlinx.coroutines.delay
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

/** Proof of holding the lease. */
data class RunPermit(val ownerId: String, val kind: LeaseKind)

/**
 * A single Execution at a time (app-android.md §7.6): the process mutex serializes the operations
 * and the `RunLease` row, read and written in one transaction, says who holds the gate.
 */
class RunGate(
    private val store: EngineStateStore,
    private val clock: EngineClock,
    private val bootId: String,
    private val newOwnerId: () -> String = { UUID.randomUUID().toString() },
) {
    /**
     * Null when another run holds the gate; a "copy now" ([userJobId]) is then noted for the owner.
     * Taking the gate for a Job serves its noted request.
     */
    suspend fun tryAcquire(kind: LeaseKind, userJobId: String? = null): RunPermit? = transaction {
        val lease = runLease()
        val free = lease == null || lease.ownerBootId != bootId ||
            clock.elapsedRealtime() - lease.heartbeatElapsed >= EXPIRY
        if (!free) {
            if (userJobId != null) putPendingUserRun(PendingUserRun(userJobId, clock.wallNow()))
            return@transaction null
        }
        val permit = RunPermit(newOwnerId(), kind)
        val now = clock.wallNow()
        putRunLease(RunLease(permit.ownerId, bootId, kind, now, now, clock.elapsedRealtime()))
        if (userJobId != null) deletePendingUserRun(userJobId)
        permit
    }

    /** False when the lease is no longer the caller's: the run must stop. */
    suspend fun renew(permit: RunPermit): Boolean = transaction { heartbeat(permit) }

    /**
     * The oldest noted request, keeping the lease to run it (and [userRunDone] once it has run);
     * otherwise frees the gate and answers null.
     */
    suspend fun releaseOrNext(permit: RunPermit): PendingUserRun? = transaction {
        if (!heartbeat(permit)) return@transaction null
        pendingUserRuns().firstOrNull().also { if (it == null) putRunLease(null) }
    }

    /** Forgets the request unless it was repeated while its Job ran. */
    suspend fun userRunDone(request: PendingUserRun): Unit = transaction {
        if (request in pendingUserRuns()) deletePendingUserRun(request.jobId)
    }

    /** Frees the gate and keeps the noted requests. */
    suspend fun release(permit: RunPermit): Unit = transaction {
        if (runLease()?.ownerId == permit.ownerId) putRunLease(null)
    }

    /** Renews every [HEARTBEAT_INTERVAL] until the lease is lost or the coroutine is cancelled. */
    suspend fun keepAlive(permit: RunPermit, wait: suspend (Duration) -> Unit = { delay(it.toMillis()) }) {
        do wait(HEARTBEAT_INTERVAL) while (renew(permit))
    }

    private fun StateTransaction.heartbeat(permit: RunPermit): Boolean {
        val lease = runLease()
        if (lease?.ownerId != permit.ownerId) return false
        putRunLease(lease.copy(heartbeatAt = clock.wallNow(), heartbeatElapsed = clock.elapsedRealtime()))
        return true
    }

    private suspend fun <T> transaction(block: StateTransaction.() -> T): T =
        processMutex.withLock { store.transaction(block) }

    companion object {
        val HEARTBEAT_INTERVAL: Duration = Duration.ofSeconds(30)
        val EXPIRY: Duration = Duration.ofSeconds(90)

        private val processMutex = Mutex()
    }
}
