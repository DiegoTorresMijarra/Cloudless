package app.devicecloud.engine.session

import app.devicecloud.engine.http.AgentIdentity
import app.devicecloud.engine.http.ChannelClock
import app.devicecloud.engine.http.HttpChannel
import app.devicecloud.engine.http.ServerAddresses
import app.devicecloud.engine.http.SessionTokens
import app.devicecloud.engine.http.SystemChannelClock
import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EngineStateStore
import kotlin.time.Duration
import kotlinx.coroutines.delay

/** Link, refresh and unlink of the Device (app-android.md §8). */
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

    suspend fun status(): SessionStatus = SessionStatus(SessionState.None)

    suspend fun link(code: String, deviceName: String): LinkedAccount = LinkedAccount("", null, null)

    suspend fun confirmLink() = Unit

    /** Returns false when the server could not be told; the credential is gone either way. */
    suspend fun rejectLink(): Boolean = false

    suspend fun unlink(mode: UnlinkMode) = Unit

    override fun accessToken(): String = ""

    override fun refreshAccessToken(rejected: String): String? = null
}
