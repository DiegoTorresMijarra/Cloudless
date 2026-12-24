package app.devicecloud.engine.session

import app.devicecloud.engine.http.AgentIdentity
import app.devicecloud.engine.http.AnswerTimeout
import app.devicecloud.engine.http.ChannelClock
import app.devicecloud.engine.http.HttpChannel
import app.devicecloud.engine.http.OwnToken
import app.devicecloud.engine.http.ServerAddresses
import app.devicecloud.engine.http.SessionTokens
import app.devicecloud.engine.http.SystemChannelClock
import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.CredentialUnreadable
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.Severity
import app.devicecloud.engine.platform.StatusNote
import app.devicecloud.engine.platform.StoredCredential
import app.devicecloud.engine.protocol.v1.ProtocolException
import java.io.IOException
import java.util.concurrent.TimeUnit
import kotlin.time.Duration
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
private const val DEVICE = "session.device_id"
private const val OWNER_USER = "session.owner_user_name"
private const val OWNER_DISPLAY = "session.owner_display_name"

/** The Device the index on this phone belongs to: another one starts without a baseline. */
private const val INDEX_DEVICE = "session.index_device_id"
private const val RELINK = "relink_required"
private const val OUTCOME_UNKNOWN = "link_outcome_unknown"

private const val SAVE_NOTE = "credential_not_persisted"

private const val MAX_RETRIES_IN_GRACE = 2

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
    channelClock: ChannelClock = SystemChannelClock,
    private val timeouts: SessionTimeouts = SessionTimeouts(),
    private val pause: suspend (Duration) -> Unit = { delay(it) },
) : SessionTokens {
    val channel = HttpChannel(servers, agent, this, log, channelClock)

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO.limitedParallelism(4))
    private val turn = Mutex()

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
        SessionStatus(current, device?.takeIf { hasAccount }?.let { LinkedAccount(it, config(OWNER_USER), config(OWNER_DISPLAY)) })
    }

    /** The exchange of the link code; it is sent once, whatever happens. */
    suspend fun link(code: String, deviceName: String): LinkedAccount = locked {
        val before = config(PHASE)
        check(unsaved == null && !alreadyLinked(before)) { "The Device is already linked." }
        // Written first: a process that dies from here on does not know whether the code was spent.
        write { putConfig(PHASE, OUTCOME_UNKNOWN) }
        linkNotSaved = false
        val issued = try {
            exchange(code, deviceName)
        } catch (e: LinkOutcomeUnknown) {
            tokens = null
            throw e
        } catch (e: IOException) {
            write { putConfig(PHASE, before) }
            throw e
        }
        val deviceId = issued.answer.optString("device_id")
        val account = LinkedAccount(
            deviceId,
            issued.answer.optString("dc_owner_user_name").ifEmpty { null },
            issued.answer.optString("dc_owner_display_name").ifEmpty { null },
        )
        try {
            // The old credential is of no use any more, and must not survive a failure to save the new one.
            credentials.delete()
            confirmed = false
            credentials.save(StoredCredential(issued.refresh, account.deviceId, servers.urls.map { it.toString() }, clock.wallNow()))
            write {
                putConfig(PHASE, null)
                putConfig(DEVICE, account.deviceId)
                putConfig(OWNER_USER, account.ownerUserName)
                putConfig(OWNER_DISPLAY, account.ownerDisplayName)
            }
        } catch (e: Exception) {
            runCatching { credentials.delete() }
            clearPhase()
            tokens = null
            linkNotSaved = true
            throw CredentialNotPersisted(e)
        }
        forgetRefreshState()
        tokens = issued.tokens
        account
    }

    suspend fun confirmLink() = locked {
        val credential = if (config(PHASE) == RELINK) null else load()
        checkNotNull(credential) { "There is no link to confirm." }
        if (credential.confirmed) return@locked
        write {
            val device = credential.deviceId
            val indexed = config(INDEX_DEVICE)
            if (indexed != null && indexed != device) {
                val owner = config(OWNER_USER)
                val display = config(OWNER_DISPLAY)
                deleteAll()
                putConfig(DEVICE, device)
                putConfig(OWNER_USER, owner)
                putConfig(OWNER_DISPLAY, display)
            }
            putConfig(INDEX_DEVICE, device)
            putConfig(PHASE, null)
        }
        try {
            credentials.save(credential.copy(confirmed = true))
        } catch (e: Exception) {
            throw CredentialNotPersisted(e)
        }
        confirmed = true
    }

    /**
     * The user says the account is not theirs, or closes the question: the link is revoked and the credential deleted. Returns
     * false when the server could not be told; the credential is gone either way, and the Device stays on the web until revoked.
     */
    suspend fun rejectLink(): Boolean = locked {
        if (config(PHASE) == RELINK || load()?.confirmed != false) return@locked true
        val revoked = try {
            tellServer(revoke = true)
            true
        } catch (e: IOException) {
            log("The rejected link could not be revoked: ${e.javaClass.simpleName}.")
            false
        }
        forgetCredential()
        clearPhase()
        revoked
    }

    /** Fails, keeping everything, when the server has to be told and cannot; [UnlinkMode.Local] never asks it. */
    suspend fun unlink(mode: UnlinkMode) = locked {
        if (mode != UnlinkMode.Local && serverHasToBeTold()) {
            tellServer(revoke = mode == UnlinkMode.Revoke)
        }
        forgetCredential()
        write { deleteAll() }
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
        val phase = config(PHASE)
        if (phase == RELINK) return true
        val credential = try {
            load()
        } catch (e: RelinkRequired) {
            return false
        }
        return credential != null && (phase != OUTCOME_UNKNOWN || !credential.confirmed)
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
                    OUTCOME_UNKNOWN -> if (unsaved == null) throw NotLinked()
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
        write { putStatusNote(StatusNote(SAVE_NOTE, Severity.Error, "{}", clock.wallNow())) }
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
    }

    /** True when there is nothing left to save. */
    private suspend fun saveAgain(): Boolean {
        val kept = unsaved ?: return true
        try {
            credentials.save(kept.credential)
        } catch (e: Exception) {
            return false
        }
        write { deleteStatusNote(SAVE_NOTE) }
        tokens = kept.tokens
        unsaved = null
        return true
    }

    /** One refresh with [refreshToken]: a lost answer is asked again with the same token while the grace lasts. */
    private fun refresh(refreshToken: String): Issued {
        val since = lostSince?.takeIf { now() - it < GRACE }
        if (since == null) {
            lostSince = null
            retriesInGrace = 0
            // Asked first, without the credential: a refresh that cannot arrive is not worth the risk of losing its answer.
            probe()
        } else if (retriesInGrace >= MAX_RETRIES_IN_GRACE) {
            throw TokenAnswerLost()
        } else {
            retriesInGrace++
        }
        val form = FormBody.Builder()
            .add("grant_type", "refresh_token")
            .add("client_id", AGENT_CLIENT)
            .add("refresh_token", refreshToken)
            .build()
        while (true) {
            val sentAt = now()
            val answer = token(form, timeouts.token)
            when {
                answer.issued != null -> {
                    lostSince = null
                    return answer.issued
                }
                !answer.lost -> throw answer.failure
                else -> {
                    val started = lostSince ?: sentAt.also { lostSince = it }
                    if (retriesInGrace >= MAX_RETRIES_IN_GRACE || now() - started >= GRACE) throw TokenAnswerLost()
                    retriesInGrace++
                }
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
    }

    private suspend fun config(key: String): String? = state.transaction { config(key) }

    private suspend fun write(block: app.devicecloud.engine.platform.StateTransaction.() -> Unit) = state.transaction(block)

    /** Runs [block] with the turn, on the threads of the session; cancelling the caller does not interrupt it. */
    private suspend fun <T> locked(block: suspend () -> T): T {
        val work = scope.async { turn.withLock { block() } }
        return withContext(NonCancellable) { work.await() }
    }

    private fun <T> blocking(block: suspend CoroutineScope.() -> T): T = runBlocking(block = block)
}
