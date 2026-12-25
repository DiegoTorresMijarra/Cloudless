package app.devicecloud.engine.http

import app.devicecloud.engine.protocol.v1.ProtocolException
import java.util.concurrent.TimeUnit
import okhttp3.HttpUrl
import okhttp3.Interceptor
import okhttp3.OkHttpClient
import okhttp3.Response

/**
 * The HTTP channel of the engine (cliente-dotnet.md §3, app-android.md §13). TLS is validated by the platform (network security
 * configuration, Q107): there is no way to change the trust from here.
 */
class HttpChannel(
    private val servers: ServerAddresses,
    agent: AgentIdentity,
    session: SessionTokens,
    log: (String) -> Unit = {},
    clock: ChannelClock = SystemChannelClock,
    random: () -> Double = Math::random,
    /**
     * Whether the server takes the protocol of this app: false on every `426`, true on the first accepted request of the v1.
     * Called on the thread of the request, before its caller sees the answer.
     */
    protocolVerdict: (accepted: Boolean) -> Unit = {},
) {
    private val state = ChannelState(servers, protocolVerdict)

    val client: OkHttpClient = OkHttpClient.Builder()
        .followRedirects(false)
        .followSslRedirects(false)
        // OkHttp would repeat requests on its own, whatever their method.
        .retryOnConnectionFailure(false)
        .connectTimeout(10, TimeUnit.SECONDS)
        .readTimeout(100, TimeUnit.SECONDS)
        .writeTimeout(100, TimeUnit.SECONDS)
        .addInterceptor(ProblemDetailsInterceptor(state, clock))
        .addInterceptor(RetryInterceptor(state, clock, random))
        .addInterceptor(AuthenticationInterceptor(state, session))
        .addInterceptor(ProtocolHeadersInterceptor(state, agent))
        .addInterceptor(RateBudgetInterceptor(state, clock))
        .addInterceptor(ServerSelectionInterceptor(state))
        .addInterceptor(TimeoutInterceptor(state))
        .addInterceptor(RedactionInterceptor(log))
        .addNetworkInterceptor(::onNetwork)
        .build()

    /** Set by a `426`: until a query of Jobs is accepted, only it and the version catalog are asked. */
    val protocolUnsupported: ProtocolException? get() = state.unsupported

    /** True when the alternative server answered last, false for the primary one, null while neither has. */
    val answeredByAlternative: Boolean? get() = state.answered?.let { it > 0 }

    /** The address of [route] (no leading slash, may carry a query) on the primary server. */
    fun url(route: String): HttpUrl = servers.urls.first().resolve(route)!!

    private fun onNetwork(chain: Interceptor.Chain): Response {
        chain.request().tag(SentMarker::class.java)?.set(true)
        val response = chain.proceed(chain.request())
        // OkHttp repeats a 503 with "Retry-After: 0" by itself, even a POST that must not be repeated.
        if (response.code != 503 || response.header("Retry-After") != "0") return response
        return response.newBuilder().header("Retry-After", "1").build()
    }
}

/** A request whose answer is allowed to take longer than the rest of it: the last chunk of an upload. */
internal class AnswerTimeout(val seconds: Int)

/** `TokenRequestTimeout` (4 s) and the 60 s without progress of a `PATCH` (app-android.md §15). */
private class TimeoutInterceptor(private val state: ChannelState) : Interceptor {
    override fun intercept(chain: Interceptor.Chain): Response {
        val route = state.route(chain.request())
        val seconds = when {
            route?.path == "connect/token" -> 4
            route?.method == "PATCH" -> 60
            else -> return chain.proceed(chain.request())
        }
        val answer = chain.request().tag(AnswerTimeout::class.java)?.seconds ?: seconds
        return chain.withConnectTimeout(seconds, TimeUnit.SECONDS)
            .withReadTimeout(answer, TimeUnit.SECONDS)
            .withWriteTimeout(seconds, TimeUnit.SECONDS)
            .proceed(chain.request())
    }
}
