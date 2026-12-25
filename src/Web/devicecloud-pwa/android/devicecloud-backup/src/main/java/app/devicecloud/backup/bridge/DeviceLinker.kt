package app.devicecloud.backup.bridge

import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.protocol.v1.ProtocolException
import app.devicecloud.engine.schedule.Scheduler
import app.devicecloud.engine.session.CredentialNotPersisted
import app.devicecloud.engine.session.DeviceSession
import app.devicecloud.engine.session.LinkOutcomeUnknown
import app.devicecloud.engine.session.LinkedAccount
import app.devicecloud.engine.session.RelinkRequired
import app.devicecloud.engine.session.SessionState
import app.devicecloud.engine.session.UnlinkMode
import com.getcapacitor.JSObject
import java.io.IOException
import kotlin.coroutines.cancellation.CancellationException
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.util.concurrent.atomic.AtomicBoolean

/** The session with the configured server and the hosts of its addresses. */
data class ServerSession(val session: DeviceSession, val host: String, val alternativeHost: String? = null) {
    /** The host the dialogs name: the one that answered, or both while neither has. */
    fun shownHost(): String = when {
        alternativeHost == null -> host
        else -> when (session.answeredByAlternative) {
            false -> host
            true -> alternativeHost
            null -> "$host o $alternativeHost"
        }
    }
}

/** `link` and `unlink` of the bridge (app-android.md §9). */
class DeviceLinker(
    private val sessions: suspend () -> ServerSession?,
    private val store: EngineStateStore,
    private val linkLock: Mutex,
    private val cache: ServerUrlCache,
    private val confirmation: LinkConfirmation,
    /** One dialog at a time, for the whole process. */
    private val busy: AtomicBoolean,
    /** Cancels the work of WorkManager. */
    private val stopWork: suspend () -> Unit,
    /** Schedules the work again; with a new link it also asks for the Jobs. */
    private val startWork: suspend () -> Unit,
    private val fallbackName: String,
    /** Runs the block once no Run is live, and lets none start meanwhile. */
    private val withoutRuns: suspend (suspend () -> Unit) -> Unit = { it() },
    /** Tells the server that the Runs it has open end here (§8.5). Never fails nor waits for long. */
    private val cancelOpenRuns: suspend () -> Unit = {},
    /** Linked or unlinked: the alerts of before may be over. */
    private val linkChanged: suspend () -> Unit = {},
    /** Takes back the «Copy now» the system holds and has not started: there is no link to run them with. */
    private val cancelWaitingCopies: () -> Unit = {},
) {
    /**
     * Exchanges [code], asks the user about the account the server answered with and confirms or revokes the link. A link
     * that stayed without confirmation (the process died with the question open) is asked about again, with no exchange.
     * [relinkDeviceId] is the Device the page asked the code for: if the exchange answers with it, rejecting does not revoke it.
     * Returns the `deviceId` of the confirmed link.
     */
    suspend fun link(code: String, deviceName: String, relinkDeviceId: String? = null): String = exclusively { server ->
        val status = server.session.status()
        // Linking over a link that was there can forget what a live Run works with: it leaves first, before the code is spent.
        val overALink = status.state == SessionState.RelinkRequired || status.state == SessionState.LinkPendingConfirmation
        var deviceId = ""
        val make: suspend () -> Unit = {
            val pending = status.account?.takeIf { status.state == SessionState.LinkPendingConfirmation }
            deviceId = makeLink(server, pending, code, deviceName, relinkDeviceId)
        }
        if (overALink) withoutRuns(make) else make()
        // The link is made: what is left to schedule comes back with the next start of the app.
        optional { startWork() }
        optional { linkChanged() }
        deviceId
    }

    private suspend fun makeLink(
        server: ServerSession,
        pending: LinkedAccount?,
        code: String,
        deviceName: String,
        relinkDeviceId: String?,
    ): String {
        val session = server.session
        val account: LinkedAccount
        val name: String
        if (pending != null) {
            account = pending
            name = store.transaction { config(DEVICE_NAME) } ?: nameOr(deviceName)
        } else {
            if (code.isBlank()) throw BridgeError("invalid_grant")
            name = nameOr(deviceName)
            account = exchange(session, code, name, relinkDeviceId)
            // Kept for a question that has to be asked again; without it, that one uses the name the page gives then.
            optional { store.transaction { putConfig(DEVICE_NAME, name) } }
        }
        if (!ask(LinkQuestion.Link(name, label(account), server.shownHost()))) {
            val existing = session.linkIsOfKnownDevice()
            val revoked = session.rejectLink()
            // A Device that keeps waiting to be relinked keeps the name the phone knows it by.
            if (!existing) optional { store.transaction { putConfig(DEVICE_NAME, null) } }
            throw BridgeError("link_rejected", JSObject().put("revoked", revoked).put("existingDevice", existing))
        }
        try {
            Scheduler.withoutPassWrites { session.confirmLink(account.deviceId) }
        } catch (_: CredentialNotPersisted) {
            throw BridgeError("credential_not_persisted")
        }
        return account.deviceId
    }

    /**
     * Asks, stops the work and unlinks. A failure keeps the link and schedules the work again. [UnlinkMode.Revoke] with a
     * credential the server has already refused fails before asking: only the web can revoke that Device.
     */
    suspend fun unlink(mode: UnlinkMode): Unit = exclusively { server ->
        if (mode == UnlinkMode.Revoke && server.session.status().state == SessionState.RelinkRequired) throw dead()
        if (!ask(LinkQuestion.Unlink(mode, server.shownHost()))) throw BridgeError("cancelled_by_user")
        var unlinked = false
        try {
            // The Run first: it may need the turn of the scheduler to leave.
            withoutRuns {
                Scheduler.withoutPassWrites {
                    stopWork()
                    // While there is a credential to ask with. A local unlink asks nothing of the server.
                    if (mode != UnlinkMode.Local) cancelOpenRuns()
                    try {
                        server.session.unlink(mode)
                    } catch (_: RelinkRequired) {
                        throw dead()
                    } catch (_: IOException) {
                        throw BridgeError("network")
                    }
                    unlinked = true
                    optional { cancelWaitingCopies() }
                    store.transaction { putConfig(DEVICE_NAME, null) }
                }
            }
        } finally {
            optional { if (unlinked) linkChanged() else startWork() }
        }
    }

    /** One of these at a time, never across a change of server, whose cached addresses it leaves stale. */
    private suspend fun <T> exclusively(action: suspend (ServerSession) -> T): T {
        if (!busy.compareAndSet(false, true)) throw BridgeError("cancelled_by_user")
        try {
            return linkLock.withLock {
                try {
                    action(sessions() ?: throw BridgeError("not_configured"))
                } finally {
                    cache.invalidate()
                }
            }
        } finally {
            busy.set(false)
        }
    }

    private suspend fun exchange(session: DeviceSession, code: String, name: String, relinkDeviceId: String?): LinkedAccount = try {
        session.link(code, name, relinkDeviceId)
    } catch (_: CredentialNotPersisted) {
        throw BridgeError("credential_not_persisted")
    } catch (_: LinkOutcomeUnknown) {
        throw BridgeError("link_outcome_unknown")
    } catch (error: ProtocolException) {
        throw BridgeError(if (error.code == "invalid_grant") "invalid_grant" else "network")
    } catch (_: IOException) {
        throw BridgeError("network")
    }

    /** A question that cannot be asked is not a yes. */
    private suspend fun ask(question: LinkQuestion): Boolean = try {
        confirmation.confirm(question)
    } catch (error: CancellationException) {
        throw error
    } catch (_: Exception) {
        false
    }

    private suspend fun optional(work: suspend () -> Unit) {
        try {
            work()
        } catch (error: CancellationException) {
            throw error
        } catch (_: Exception) {
            // Left to the next start of the app.
        }
    }

    private fun nameOr(deviceName: String) = displayable(unquoted(deviceName)).ifEmpty { fallbackName }

    /** «Lucía (lucia)», with whichever of the two names the server gave. */
    private fun label(account: LinkedAccount): String {
        val display = displayable(account.ownerDisplayName.orEmpty())
        val user = displayable(account.ownerUserName.orEmpty())
        return when {
            display.isEmpty() -> user
            user.isEmpty() -> display
            else -> "$display ($user)"
        }
    }

    private fun dead() = BridgeError(null, JSObject().put("credentialState", SessionState.RelinkRequired.wire()))

    companion object {
        /** Key of `state.db` with the name the Device was linked with. */
        const val DEVICE_NAME = "bridge.device_name"
    }
}

/** The name of a state in `getDeviceStatus` (app-android.md §9). */
internal fun SessionState.wire(): String = name.replace(Regex("(?<=.)(?=[A-Z])"), "_").lowercase()
