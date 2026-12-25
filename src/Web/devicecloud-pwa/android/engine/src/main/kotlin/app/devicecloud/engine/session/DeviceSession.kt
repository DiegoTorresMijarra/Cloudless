package app.devicecloud.engine.session

import app.devicecloud.engine.alert.AlertRules
import app.devicecloud.engine.http.AgentIdentity
import app.devicecloud.engine.http.AnswerTimeout
import app.devicecloud.engine.http.ChannelClock
import app.devicecloud.engine.http.HttpChannel
import app.devicecloud.engine.http.OwnToken
import app.devicecloud.engine.http.ServerAddresses
import app.devicecloud.engine.http.SessionTokens
import app.devicecloud.engine.http.SystemChannelClock
import app.devicecloud.engine.platform.CredentialKeyUnusable
import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.CredentialUnreadable
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.Severity
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.platform.StatusNote
import app.devicecloud.engine.platform.StoredCredential
import app.devicecloud.engine.protocol.v1.ProtocolException
import app.devicecloud.engine.schedule.Scheduler.Companion.forgetSchedule
import java.io.IOException
import java.util.concurrent.TimeUnit
import kotlin.time.Duration
import kotlin.time.Duration.Companion.milliseconds
import kotlin.time.Duration.Companion.minutes
import kotlin.time.Duration.Companion.seconds
import kotlin.time.toKotlinDuration
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import okhttp3.Call
import okhttp3.EventListener
import okhttp3.FormBody
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import org.json.JSONException
import org.json.JSONObject

private const val AGENT_CLIENT = "devicecloud-agent"
private const val SCOPE = "offline_access dc.api"
private const val LINK_GRANT = "urn:devicecloud:params:oauth:grant-type:device_link_code"

private const val PHASE = "session.phase"
/** Who is linked, for the writes of an answer that was asked in its name. */
internal const val SESSION_DEVICE = "session.device_id"
private const val DEVICE = SESSION_DEVICE
private const val OWNER_USER = "session.owner_user_name"
private const val OWNER_DISPLAY = "session.owner_display_name"

/** The Device the index on this phone belongs to: another one starts without a baseline. */
private const val INDEX_DEVICE = "session.index_device_id"
private const val RELINK = "relink_required"

/** The Device of a link that waits for its confirmation, when this phone already had it. */
private const val KNOWN_DEVICE = "session.known_device"

/** The Device the page asked to relink: the exchange that answers with it is of a Device that already existed. */
private const val RELINK_DEVICE = "session.relink_device_id"
private const val OUTCOME_UNKNOWN = "link_outcome_unknown"

/** Set while [PHASE] is [OUTCOME_UNKNOWN] and the stored credential was already dead when the link was tried. */
private const val DEAD_CREDENTIAL = "session.credential_dead"

/** The id of the Device as the rest of the engine reads it. */
private const val ENGINE_DEVICE = "deviceId"
private val SESSION_KEYS = listOf(PHASE, DEVICE, OWNER_USER, OWNER_DISPLAY, INDEX_DEVICE, DEAD_CREDENTIAL, KNOWN_DEVICE, RELINK_DEVICE, ENGINE_DEVICE)

private const val SAVE_NOTE = "credential_not_persisted"

private const val MAX_RETRIES_IN_GRACE = 2

/** A `429` or a `503` that asks to wait is honoured this many times within one refresh. */
private const val MAX_REFUSALS_IN_GRACE = 3

/** When each retry leaves, counted from the request whose answer was lost: apart, so that a short cut of the network passes. */
private val RETRY_AT = listOf(3.seconds, 6500.milliseconds)

/** A second less than the server's 10 s, so that the last retry arrives inside them. */
private val GRACE = 9.seconds
private val FIRST_SAVE_RETRY = 1.seconds
private val MAX_SAVE_RETRY = 5.minutes

/** From this many failed reads in a row a new link is offered. */
private const val FAILED_LOADS_BEFORE_OFFERING_RELINK = 3

/**
 * Link, refresh and unlink of the Device (app-android.md §8), with the rules of agente-pc.md §7.2: the new refresh token is saved
 * before it is used, there is one refresh at a time, and only the server or an unreadable credential end the link.
 *
 * Whether the link is pending or confirmed is saved in the credential itself; the local state only holds what can be lost without
 * harm when `state.db` is made again.
 *
 * Everything that touches the credential runs on threads of its own, so a caller that blocks in [accessToken] never holds the
 * thread the work needs, and a cancelled caller does not stop a refresh half way.
 */
class DeviceSession(
    private val servers: ServerAddresses,
    agent: AgentIdentity,
    private val credentials: CredentialStore,
    private val state: EngineStateStore,
    private val clock: EngineClock,
    private val log: (String) -> Unit = {},
    private val channelClock: ChannelClock = SystemChannelClock,
    private val timeouts: SessionTimeouts = SessionTimeouts(),
    private val pause: suspend (Duration) -> Unit = { delay(it) },
) : SessionTokens {
    val channel = HttpChannel(servers, agent, this, log, channelClock, protocolVerdict = { protocolAnswered(agent.appVersion, it) })

    /** Which of the two configured addresses answered last ([HttpChannel.answeredByAlternative]). */
    val answeredByAlternative: Boolean? get() = channel.answeredByAlternative

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO.limitedParallelism(4))

    private companion object {
        /** One for the whole process: two sessions over the same store must not present the same token at once. */
        val turn = Mutex()
    }

    /**
     * The note of a server that refuses this app, written where any `426` arrives and taken back by an accepted request
     * (§11), so that the alerts and the next process know it. No request is made inside a transaction.
     */
    private fun protocolAnswered(appVersion: String, accepted: Boolean) {
        try {
            runBlocking {
                state.transaction {
                    if (accepted) {
                        deleteStatusNote(AlertRules.PROTOCOL_NOTE)
                    } else {
                        val detail = JSONObject().put("appVersion", appVersion).toString()
                        putStatusNote(StatusNote(AlertRules.PROTOCOL_NOTE, Severity.Error, detail, clock.wallNow()))
                    }
                }
            }
        } catch (e: Exception) {
            log("The answer about the protocol could not be written: ${e.javaClass.simpleName}.")
        }
    }

    private class Tokens(val access: String, val issuedAt: Duration, val lifetime: Duration)

    private class Issued(val tokens: Tokens, val refresh: String, val answer: JSONObject)

    /** Tokens the server has already rotated and the phone has not saved yet. */
    private class Unsaved(val credential: StoredCredential, val tokens: Tokens, val retry: Job)

    // All of these are read and written while holding [turn].
    private var tokens: Tokens? = null
    private var unsaved: Unsaved? = null
    private var lostSince: Duration? = null
    private var retriesInGrace = 0
    private var failedLoads = 0
    private var linkNotSaved = false

    /** The credential is known to be confirmed, so that a token at hand needs no read of the store. */
    private var confirmed = false

    private var inFlight: Deferred<String>? = null

    /** Throws [CredentialNotLoaded] when the credential cannot be read just now and nothing is known about it yet. */
    suspend fun status(): SessionStatus = locked {
        var phase = config(PHASE)
        var credential: StoredCredential? = null
        if (phase != RELINK) {
            try {
                credential = load()
            } catch (e: RelinkRequired) {
                phase = RELINK
            } catch (e: CredentialNotLoaded) {
                if (phase == null && !confirmed && failedLoads < FAILED_LOADS_BEFORE_OFFERING_RELINK) throw e
            }
        }
        // An unconfirmed credential proves that the exchange went well, whatever was written before it.
        val pending = credential?.confirmed == false
        val active = credential?.confirmed == true || (credential == null && confirmed)
        val current = when {
            channel.protocolUnsupported != null -> SessionState.ProtocolUnsupported
            unsaved != null || linkNotSaved -> SessionState.CredentialNotPersisted
            phase == RELINK -> SessionState.RelinkRequired
            failedLoads >= FAILED_LOADS_BEFORE_OFFERING_RELINK -> SessionState.CredentialUnreadable
            pending -> SessionState.LinkPendingConfirmation
            phase == OUTCOME_UNKNOWN -> SessionState.LinkOutcomeUnknown
            active -> SessionState.Active
            else -> SessionState.None
        }
        val hasAccount = pending || phase == RELINK || (phase == null && active)
        val device = credential?.deviceId ?: config(DEVICE)
        // The names saved for another Device belong to another account.
        val named = device != null && device == config(DEVICE)
        val account = device?.takeIf { hasAccount }?.let {
            LinkedAccount(it, config(OWNER_USER).takeIf { named }, config(OWNER_DISPLAY).takeIf { named })
        }
        SessionStatus(current, account)
    }

    /**
     * The exchange of the link code; it is sent once, whatever happens. [relinkDeviceId] is the Device the code was asked for,
     * when the user chose to relink one: the phone itself may know nothing of it (a reinstalled app).
     */
    suspend fun link(code: String, deviceName: String, relinkDeviceId: String? = null): LinkedAccount = locked {
        val before = config(PHASE)
        val dead = credentialDead()
        check(unsaved == null && !alreadyLinked(before)) { "The Device is already linked." }
        // Written first: a process that dies from here on does not know whether the code was spent.
        write {
            putConfig(PHASE, OUTCOME_UNKNOWN)
            putConfig(DEAD_CREDENTIAL, "1".takeIf { dead })
            putConfig(RELINK_DEVICE, relinkDeviceId)
        }
        linkNotSaved = false
        val issued = try {
            exchange(code, deviceName)
        } catch (e: LinkOutcomeUnknown) {
            tokens = null
            throw e
        } catch (e: IOException) {
            restorePhase(before, dead)
            throw e
        }
        val deviceId = issued.answer.optString("device_id")
        val account = LinkedAccount(
            deviceId,
            issued.answer.optString("dc_owner_user_name").ifEmpty { null },
            issued.answer.optString("dc_owner_display_name").ifEmpty { null },
        )
        try {
            replaceCredential(StoredCredential(issued.refresh, account.deviceId, servers.urls.map { it.toString() }, clock.wallNow()))
        } catch (e: Exception) {
            log("The credential of the new link could not be saved: ${e.javaClass.simpleName}.")
            runCatching { restorePhase(before, dead) }
            tokens = null
            linkNotSaved = true
            throw CredentialNotPersisted(e)
        }
        forgetRefreshState()
        confirmed = false
        tokens = issued.tokens
        try {
            write {
                putConfig(PHASE, null)
                putConfig(DEAD_CREDENTIAL, null)
                // Read before the new Device is written over what the phone had. The server does not say whether it existed.
                val known = config(DEVICE) == account.deviceId || config(INDEX_DEVICE) == account.deviceId
                putConfig(KNOWN_DEVICE, account.deviceId.takeIf { known })
                putConfig(DEVICE, account.deviceId)
                putConfig(OWNER_USER, account.ownerUserName)
                putConfig(OWNER_DISPLAY, account.ownerDisplayName)
            }
        } catch (e: Exception) {
            // The credential is saved and says by itself that the link waits for its confirmation.
            log("The state of the new link could not be written: ${e.javaClass.simpleName}.")
        }
        account
    }

    /** Saving is atomic, so the stored credential is only deleted first when its key no longer serves to save. */
    private suspend fun replaceCredential(credential: StoredCredential) {
        try {
            credentials.save(credential)
        } catch (e: CredentialKeyUnusable) {
            credentials.delete()
            confirmed = false
            credentials.save(credential)
        }
    }

    private suspend fun restorePhase(before: String?, dead: Boolean) = write {
        putConfig(PHASE, before)
        putConfig(RELINK_DEVICE, null)
        putConfig(DEAD_CREDENTIAL, "1".takeIf { dead && before == OUTCOME_UNKNOWN })
    }

    /** The server has already refused what is stored: it is never presented again. */
    private suspend fun credentialDead(): Boolean = when (config(PHASE)) {
        RELINK -> true
        OUTCOME_UNKNOWN -> config(DEAD_CREDENTIAL) != null
        else -> false
    }

    /** [deviceId] is the Device whose account the user was shown. */
    suspend fun confirmLink(deviceId: String) = locked {
        val credential = if (config(PHASE) == RELINK) null else load()
        checkNotNull(credential) { "There is no link to confirm." }
        check(credential.deviceId == deviceId) { "The link to confirm is not the one that was shown." }
        if (credential.confirmed) return@locked
        write {
            val device = credential.deviceId
            // Unknown counts as another: after `state.db` is made again, what is indexed may be anyone's.
            if (config(INDEX_DEVICE) != device) {
                forgetSchedule()
                deleteBackupData()
            }
            if (config(DEVICE) != device) {
                putConfig(OWNER_USER, null)
                putConfig(OWNER_DISPLAY, null)
            }
            putConfig(DEVICE, device)
            putConfig(INDEX_DEVICE, device)
            putConfig(PHASE, null)
            putConfig(DEAD_CREDENTIAL, null)
            putConfig(KNOWN_DEVICE, null)
            putConfig(RELINK_DEVICE, null)
        }
        try {
            credentials.save(credential.copy(confirmed = true))
        } catch (e: Exception) {
            throw CredentialNotPersisted(e)
        }
        confirmed = true
    }

    /** Whether the link that waits for its confirmation renews a Device this phone already had. */
    suspend fun linkIsOfKnownDevice(): Boolean = locked {
        val pending = load()?.takeIf { !it.confirmed }
        pending != null && knownDevice(pending.deviceId)
    }

    private suspend fun knownDevice(deviceId: String): Boolean = state.transaction {
        // With the state of the new link unwritten, what the phone had is still there to compare with.
        config(KNOWN_DEVICE) == deviceId || config(RELINK_DEVICE) == deviceId ||
            (config(PHASE) == OUTCOME_UNKNOWN && (config(DEVICE) == deviceId || config(INDEX_DEVICE) == deviceId))
    }

    /**
     * The user says the account is not theirs, or closes the question: the credential of the link is deleted. A new Device is
     * revoked; false when the server could not be told, so it stays on the web until revoked. A Device the phone already had
     * is never revoked (false): the server is told to close the credential and the phone keeps waiting to be relinked.
     */
    suspend fun rejectLink(): Boolean = locked {
        val pending = load()
        if (config(PHASE) == RELINK || pending?.confirmed != false) return@locked true
        val known = knownDevice(pending.deviceId)
        val told = try {
            tellServer(revoke = !known)
            true
        } catch (e: IOException) {
            log("The server could not be told about the rejected link: ${e.javaClass.simpleName}.")
            false
        }
        forgetCredential()
        if (known) {
            write {
                // The state of the new link may not have been written: the phone waits to relink this Device and no other.
                if (config(DEVICE) != pending.deviceId) {
                    putConfig(DEVICE, pending.deviceId)
                    putConfig(OWNER_USER, null)
                    putConfig(OWNER_DISPLAY, null)
                }
                putConfig(PHASE, RELINK)
                putConfig(DEAD_CREDENTIAL, null)
                putConfig(KNOWN_DEVICE, null)
                putConfig(RELINK_DEVICE, null)
            }
        } else {
            clearPhase()
        }
        told && !known
    }

    /**
     * Fails, keeping everything, when the server has to be told and cannot; [UnlinkMode.Local] never asks it. A credential the
     * server has already refused is not presented: there is nothing to tell for [UnlinkMode.Relink], and [UnlinkMode.Revoke]
     * fails with [RelinkRequired], since only the web can revoke that Device.
     */
    suspend fun unlink(mode: UnlinkMode) = locked {
        if (mode != UnlinkMode.Local) {
            val tell = serverHasToBeTold()
            if (credentialDead()) {
                if (mode == UnlinkMode.Revoke) throw RelinkRequired()
            } else if (tell) {
                tellServer(revoke = mode == UnlinkMode.Revoke)
            }
        }
        forgetCredential()
        // The settings of the app (addresses, origin, generation of the index) are not of the account.
        write {
            forgetSchedule()
            deleteBackupData()
            SESSION_KEYS.forEach { putConfig(it, null) }
        }
    }

    /** A link that waits for its confirmation, is confirmed or needs renewing is in the way of a new one. */
    private suspend fun alreadyLinked(phase: String?): Boolean {
        if (phase == RELINK || failedLoads >= FAILED_LOADS_BEFORE_OFFERING_RELINK) return false
        val credential = try {
            load()
        } catch (e: RelinkRequired) {
            return false
        }
        // With an unknown outcome, a confirmed credential is the one the lost exchange was meant to replace.
        return credential != null && !(phase == OUTCOME_UNKNOWN && credential.confirmed)
    }

    private suspend fun serverHasToBeTold(): Boolean {
        if (credentialDead()) return false
        return try {
            load() != null
        } catch (e: RelinkRequired) {
            false
        }
    }

    override fun accessToken(): String = blocking {
        turn.withLock {
            usable()?.let { return@blocking it }
        }
        refreshOnce(rejected = null).await()
    }

    override fun refreshAccessToken(rejected: String): String? = blocking {
        try {
            var token = refreshOnce(rejected).await()
            // A flight that started before [rejected] was in use can hand it back without having refreshed.
            while (token == rejected) token = refreshOnce(rejected).await()
            token
        } catch (e: RelinkRequired) {
            null
        } catch (e: NotLinked) {
            null
        }
    }

    override fun rejectedAfterRefresh(token: String) = blocking {
        turn.withLock {
            if (tokens?.access == token) requireRelink()
        }
    }

    /** The token at hand, when the Device may use it and it is not about to expire. */
    private suspend fun usable(): String? {
        if (config(PHASE) != null || !confirmed) return null
        if (unsaved != null) throw CredentialNotPersisted()
        return tokens?.takeIf { fresh(it) }?.access
    }

    private fun fresh(token: Tokens) = now() - token.issuedAt < token.lifetime * 2 / 3

    private fun now(): Duration = clock.elapsedRealtime().toKotlinDuration()

    /** Whoever arrives while a refresh is running waits for that one, and gets its token or its failure. */
    private fun refreshOnce(rejected: String?): Deferred<String> = synchronized(scope) {
        inFlight?.takeIf { it.isActive } ?: scope.async {
            turn.withLock {
                when (config(PHASE)) {
                    RELINK -> throw RelinkRequired()
                    // A link with no answer does not take away a credential that was working.
                    OUTCOME_UNKNOWN -> if (unsaved == null && (credentialDead() || load()?.confirmed != true)) throw NotLinked()
                    else -> if (unsaved == null && !confirmed && load()?.confirmed != true) throw NotLinked()
                }
                renew(rejected)
            }
        }.also { inFlight = it }
    }

    /** A token other than [rejected], refreshing only when the one at hand does not serve. */
    private suspend fun renew(rejected: String?): String {
        if (unsaved != null) throw CredentialNotPersisted()
        tokens?.takeIf { it.access != rejected && fresh(it) }?.let { return it.access }
        val credential = load() ?: run {
            clearPhase()
            throw NotLinked()
        }
        val issued = try {
            refresh(credential.refreshToken)
        } catch (e: ProtocolException) {
            if (e.code != "invalid_grant") throw e
            requireRelink()
            throw RelinkRequired()
        }
        val rotated = credential.copy(refreshToken = issued.refresh, issuedAt = clock.wallNow())
        try {
            credentials.save(rotated)
        } catch (e: Exception) {
            keepUntilSaved(rotated, issued.tokens, e)
            throw CredentialNotPersisted(e)
        }
        tokens = issued.tokens
        return issued.tokens.access
    }

    private suspend fun keepUntilSaved(credential: StoredCredential, issued: Tokens, cause: Exception) {
        log("The new credential could not be saved: ${cause.javaClass.simpleName}. It is kept in memory and saved again.")
        val retry = scope.launch {
            var wait = FIRST_SAVE_RETRY
            while (true) {
                pause(wait)
                val saved = turn.withLock { saveAgain() }
                if (saved) return@launch
                wait = minOf(wait * 2, MAX_SAVE_RETRY)
            }
        }
        tokens = null
        unsaved = Unsaved(credential, issued, retry)
        // Only after the token is safe in memory, and without depending on it: a full disk fails here too.
        note { putStatusNote(StatusNote(SAVE_NOTE, Severity.Error, "{}", clock.wallNow())) }
    }

    /** A write whose loss does no harm. */
    private suspend fun note(block: StateTransaction.() -> Unit) {
        runCatching { write(block) }.onFailure { log("The state could not be written: ${it.javaClass.simpleName}.") }
    }

    /** True when there is nothing left to save. */
    private suspend fun saveAgain(): Boolean {
        val kept = unsaved ?: return true
        try {
            credentials.save(kept.credential)
        } catch (e: Exception) {
            return false
        }
        tokens = kept.tokens
        unsaved = null
        note { deleteStatusNote(SAVE_NOTE) }
        return true
    }

    /**
     * One refresh with [refreshToken]. A lost answer is asked again with the same token while the grace lasts, at the moments of
     * [RETRY_AT]. A retry that never left, or that was answered `429` or `503`, did not spend the token and is not counted. Once
     * the grace is over, the next call presents the same token again: it is all the phone has (agente-pc.md §7.2).
     */
    private fun refresh(refreshToken: String): Issued {
        val since = lostSince?.takeIf { now() - it < GRACE }
        if (since == null) {
            forgetRefreshState()
            // Asked first, without the credential: a refresh that cannot arrive is not worth the risk of losing its answer.
            probe()
        }
        val form = FormBody.Builder()
            .add("grant_type", "refresh_token")
            .add("client_id", AGENT_CLIENT)
            .add("refresh_token", refreshToken)
            .build()
        var refusals = 0
        while (true) {
            lostSince?.let { started ->
                if (retriesInGrace >= MAX_RETRIES_IN_GRACE) throw TokenAnswerLost()
                val wait = (started + RETRY_AT[retriesInGrace] - now()).coerceAtLeast(Duration.ZERO)
                if (now() + wait - started >= GRACE) throw TokenAnswerLost()
                if (wait > Duration.ZERO) channelClock.sleep(wait) { false }
            }
            val sentAt = now()
            val answer = token(form, timeouts.token)
            if (answer.issued != null) {
                lostSince = null
                return answer.issued
            }
            if (answer.lost) {
                if (lostSince == null) lostSince = sentAt else retriesInGrace++
            } else {
                val started = lostSince ?: throw answer.failure
                val wait = (answer.failure as? ProtocolException)?.takeIf { it.status == 429 || it.status == 503 }?.retryAfter
                if (wait == null || ++refusals > MAX_REFUSALS_IN_GRACE || now() + wait - started >= GRACE) throw answer.failure
                channelClock.sleep(wait) { false }
            }
        }
    }

    /** The server answers, and it is the server: a captive portal answers `200` with a page. */
    private fun probe() {
        val request = Request.Builder().url(channel.url(".well-known/openid-configuration")).build()
        channel.client.newCall(request).also { it.timeout().timeout(timeouts.probe.inWholeMilliseconds, TimeUnit.MILLISECONDS) }.execute().use {
            val issuer = try {
                JSONObject(it.body.string()).optString("issuer")
            } catch (e: JSONException) {
                ""
            }
            if (issuer.isEmpty()) throw IOException("What answered is not the server.")
        }
    }

    private fun exchange(code: String, deviceName: String): Issued {
        val form = FormBody.Builder()
            .add("grant_type", LINK_GRANT)
            .add("client_id", AGENT_CLIENT)
            .add("link_code", code)
            .add("device_name", deviceName)
            .add("platform", "android")
            .add("scope", SCOPE)
            .build()
        val answer = token(form, timeouts.link)
        answer.issued?.takeIf { it.answer.optString("device_id").isNotEmpty() }?.let { return it }
        // A 429 or a 503 did nothing with the code, and nor did a request that never left.
        val refused = (answer.failure as? ProtocolException)?.status.let { it == 429 || it == 503 }
        if ((answer.issued == null && !answer.lost) || refused) throw answer.failure
        throw LinkOutcomeUnknown()
    }

    /** Either [issued], or [failure]; [lost] when the request left and nothing usable came back. */
    private class Answer(val issued: Issued?, val failure: IOException, val lost: Boolean)

    private fun token(form: FormBody, limit: Duration): Answer {
        var sent = false
        val client = channel.client.newBuilder()
            .callTimeout(limit.inWholeMilliseconds, TimeUnit.MILLISECONDS)
            .eventListener(object : EventListener() {
                override fun requestHeadersStart(call: Call) {
                    sent = true
                }
            })
            .build()
        val request = Request.Builder().url(channel.url("connect/token")).post(form)
            .tag(AnswerTimeout::class.java, AnswerTimeout(limit.inWholeSeconds.toInt().coerceAtLeast(1)))
            .build()
        val start = now()
        return try {
            client.newCall(request).execute().use { response ->
                val json = JSONObject(response.body.string())
                val access = json.optString("access_token")
                val refresh = json.optString("refresh_token")
                val lifetime = json.optLong("expires_in")
                if (access.isEmpty() || refresh.isEmpty() || lifetime <= 0) {
                    Answer(null, TokenAnswerLost(), lost = true)
                } else {
                    Answer(Issued(Tokens(access, start, lifetime.seconds), refresh, json), TokenAnswerLost(), lost = false)
                }
            }
        } catch (e: ProtocolException) {
            val status = e.status
            Answer(null, e, lost = status == null || (status >= 500 && status != 503))
        } catch (e: IOException) {
            Answer(null, e, lost = sent)
        } catch (e: JSONException) {
            // Not chained: the message of a JSONException quotes the body, tokens included.
            Answer(null, TokenAnswerLost(), lost = true)
        }
    }

    /** `POST /api/devices/me/unlink`; returns when the server has closed the session of the Device, now or before. */
    private suspend fun tellServer(revoke: Boolean) {
        if (unsaved != null) throw CredentialNotPersisted()
        var rejected: String? = null
        repeat(2) {
            val access = try {
                renew(rejected)
            } catch (e: RelinkRequired) {
                // Nothing left to unlink, but nobody has revoked the Device either.
                if (revoke) throw e
                return
            } catch (e: NotLinked) {
                return
            }
            val request = Request.Builder()
                .url(channel.url("api/devices/me/unlink"))
                .header("Authorization", "Bearer $access")
                .tag(OwnToken::class.java, OwnToken)
                .post(JSONObject().put("revoke", revoke).toString().toRequestBody("application/json".toMediaType()))
                .build()
            try {
                channel.client.newCall(request).execute().close()
                return
            } catch (e: ProtocolException) {
                if (e.status == 409 && e.code == "device_not_active") return
                if (e.status != 401) throw e
                rejected = access
            }
        }
    }

    /** Null when there is no credential. An unreadable one is deleted; any other failure deletes nothing. */
    private suspend fun load(): StoredCredential? {
        val credential = try {
            credentials.load()
        } catch (e: CredentialUnreadable) {
            runCatching { credentials.delete() }
            requireRelink()
            throw RelinkRequired()
        } catch (e: Exception) {
            failedLoads++
            log("The credential could not be read (${e.javaClass.simpleName}), $failedLoads in a row.")
            throw CredentialNotLoaded(e)
        }
        failedLoads = 0
        confirmed = credential?.confirmed == true
        // Missing when `state.db` was made again: recorded now, so that a link with another Device starts from nothing.
        if (credential?.confirmed == true && config(INDEX_DEVICE) == null) note { putConfig(INDEX_DEVICE, credential.deviceId) }
        return credential
    }

    private suspend fun requireRelink() {
        write { putConfig(PHASE, RELINK) }
        forgetRefreshState()
        tokens = null
        failedLoads = 0
        confirmed = false
    }

    private suspend fun forgetCredential() {
        credentials.delete()
        unsaved?.retry?.cancel()
        unsaved = null
        forgetRefreshState()
        tokens = null
        failedLoads = 0
        linkNotSaved = false
        confirmed = false
    }

    private fun forgetRefreshState() {
        lostSince = null
        retriesInGrace = 0
    }

    private suspend fun clearPhase() = write {
        putConfig(PHASE, null)
        putConfig(DEVICE, null)
        putConfig(OWNER_USER, null)
        putConfig(OWNER_DISPLAY, null)
        putConfig(RELINK_DEVICE, null)
    }

    private suspend fun config(key: String): String? = state.transaction { config(key) }

    private suspend fun write(block: StateTransaction.() -> Unit) = state.transaction(block)

    /** Runs [block] with the turn, on the threads of the session; cancelling the caller does not interrupt it. */
    private suspend fun <T> locked(block: suspend () -> T): T {
        val work = scope.async { turn.withLock { block() } }
        return withContext(NonCancellable) { work.await() }
    }

    private fun <T> blocking(block: suspend CoroutineScope.() -> T): T = runBlocking(block = block)
}
