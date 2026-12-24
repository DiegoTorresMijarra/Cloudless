package app.devicecloud.engine.http

import app.devicecloud.engine.protocol.v1.ProtocolException
import okhttp3.HttpUrl
import okhttp3.OkHttpClient

/** The HTTP channel of the engine (cliente-dotnet.md §3, app-android.md §13). */
class HttpChannel(
    private val servers: ServerAddresses,
    agent: AgentIdentity,
    session: SessionTokens,
    log: (String) -> Unit = {},
    clock: ChannelClock = SystemChannelClock,
    random: () -> Double = Math::random,
) {
    val client: OkHttpClient = OkHttpClient()

    /** Set by the first `426`: from then on only the version catalog is asked. */
    val protocolUnsupported: ProtocolException? get() = null

    /** The address of [route] (no leading slash, may carry a query) on the primary server. */
    fun url(route: String): HttpUrl = servers.urls.first().resolve(route)!!
}
