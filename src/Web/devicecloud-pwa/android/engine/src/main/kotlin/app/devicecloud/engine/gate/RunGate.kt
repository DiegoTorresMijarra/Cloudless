package app.devicecloud.engine.gate

import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.LeaseKind
import app.devicecloud.engine.platform.PendingUserRun
import app.devicecloud.engine.platform.RunLease
import app.devicecloud.engine.platform.StateTransaction
import java.time.Duration
import java.time.Instant
import java.util.UUID
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.isActive
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull

/** Proof of holding the lease. */
data class RunPermit(val ownerId: String, val kind: LeaseKind, val request: PendingUserRun? = null)

/** The lease is someone else's now: nothing was written and the run must stop. */
class LeaseLost : Exception("The run lease belongs to another owner")

/**
 * A single Execution at a time (app-android.md §7.6): the process mutex serializes the operations
 * and the `RunLease` row, read and written in one transaction, says who holds the gate.
 */
class RunGate(
    private val store: EngineStateStore,
    private val clock: EngineClock,
    private val bootId: String,
    private val newOwnerId: () -> String = { UUID.randomUUID().toString() },
    private val mutex: Mutex = processMutex,
) {
    @Volatile private var shut = false

    /**
     * A "copy now" ([userJobId]) is noted before anything else and stays until [userRunDone]: a run
     * that dies or is rejected leaves it to the next owner. Null when another run holds the gate;
     * a caller cancelled meanwhile does not keep it either. [orderedAt] is when the user asked for it, for
     * an order carried by something the system may start again; it never replaces a newer one of the Job.
     */
    suspend fun tryAcquire(kind: LeaseKind, userJobId: String? = null, orderedAt: Instant? = null): RunPermit? {
        val permit = transaction {
            if (shut) return@transaction null
            val now = clock.wallNow()
            val request = userJobId?.let { noteOrder(it, orderedAt, now) }
            val lease = runLease()
            if (lease != null && !free(lease)) return@transaction null
            val permit = RunPermit(newOwnerId(), kind, request)
            putRunLease(RunLease(permit.ownerId, bootId, kind, now, now, clock.elapsedRealtime()))
            permit
        }
        if (permit != null && !currentCoroutineContext().isActive) release(permit)
        currentCoroutineContext().ensureActive()
        return permit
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

    /** Everything the engine writes during a run goes through here, checked in the same transaction. */
    suspend fun <T> transaction(permit: RunPermit, block: StateTransaction.() -> T): T = transaction {
        if (runLease()?.ownerId != permit.ownerId) throw LeaseLost()
        block()
    }

    /** Forgets the request unless it was repeated while its Job ran, or the lease is no longer the caller's. */
    suspend fun userRunDone(permit: RunPermit, request: PendingUserRun): Unit = transaction {
        if (runLease()?.ownerId == permit.ownerId && request in pendingUserRuns()) deletePendingUserRun(request.jobId)
    }

    /** Frees the gate and keeps the noted requests. */
    suspend fun release(permit: RunPermit): Unit = transaction {
        if (runLease()?.ownerId == permit.ownerId) putRunLease(null)
    }

    /** Renews every [HEARTBEAT_INTERVAL] until the lease is lost or the coroutine is cancelled. */
    suspend fun keepAlive(permit: RunPermit, wait: suspend (Duration) -> Unit = { delay(it.toMillis()) }) {
        do wait(HEARTBEAT_INTERVAL) while (renew(permit))
    }

    /**
     * Runs [block] with no Execution (§8.5): from now on this instance gives the gate to nobody and notes no
     * "copy now", [signal] tells the holder to stop and [block] waits for it to leave. False, without running
     * [block], when it is still there after [limit].
     */
    suspend fun whileShut(limit: Duration, signal: () -> Unit, block: suspend () -> Unit): Boolean {
        shut = true
        try {
            signal()
            withTimeoutOrNull(limit.toMillis()) {
                while (transaction { runLease().let { it != null && !free(it) } }) delay(SHUT_POLL.toMillis())
            } ?: return false
            block()
            return true
        } finally {
            shut = false
        }
    }

    /** Left behind by another boot of the process, or without a heartbeat for [EXPIRY]. */
    private fun free(lease: RunLease): Boolean =
        lease.ownerBootId != bootId || clock.elapsedRealtime() - lease.heartbeatElapsed >= EXPIRY

    private fun StateTransaction.noteOrder(jobId: String, orderedAt: Instant?, now: Instant): PendingUserRun {
        val noted = pendingUserRuns().firstOrNull { it.jobId == jobId }
        if (orderedAt != null && noted != null && noted.requestedAt > orderedAt) return noted
        return PendingUserRun(jobId, orderedAt ?: now).also(::putPendingUserRun)
    }

    private fun StateTransaction.heartbeat(permit: RunPermit): Boolean {
        val lease = runLease()
        if (lease?.ownerId != permit.ownerId) return false
        putRunLease(lease.copy(heartbeatAt = clock.wallNow(), heartbeatElapsed = clock.elapsedRealtime()))
        return true
    }

    /** Not cancellable: a cancelled run must still be able to free the gate. */
    private suspend fun <T> transaction(block: StateTransaction.() -> T): T =
        withContext(NonCancellable) { mutex.withLock { store.transaction(block) } }

    companion object {
        val HEARTBEAT_INTERVAL: Duration = Duration.ofSeconds(30)
        val EXPIRY: Duration = Duration.ofSeconds(90)

        private val SHUT_POLL: Duration = Duration.ofMillis(50)

        private val processMutex = Mutex()
    }
}
