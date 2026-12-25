package app.devicecloud.engine.http

import app.devicecloud.engine.protocol.v1.ProtocolException
import java.io.IOException
import java.io.InterruptedIOException
import java.util.Collections
import java.util.WeakHashMap
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import okhttp3.Connection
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

    /** The connections that have already carried a request. */
    private val usedConnections = Collections.synchronizedSet(Collections.newSetFromMap(WeakHashMap<Connection, Boolean>()))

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
        // Below the choice of server: the second send goes to the same one.
        .addInterceptor(ClosedConnectionInterceptor())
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
        chain.connection()?.let { chain.request().tag(ReusedMarker::class.java)?.set(!usedConnections.add(it)) }
        val response = chain.proceed(chain.request())
        // OkHttp repeats a 503 with "Retry-After: 0" by itself, even a POST that must not be repeated.
        if (response.code != 503 || response.header("Retry-After") != "0") return response
        return response.newBuilder().header("Retry-After", "1").build()
    }
}

/** Marks, in a network interceptor, that the connection of the request had carried another one before. */
private class ReusedMarker : AtomicBoolean()

/**
 * A server closes the connections it has kept idle, and the next request on one of them ends without any answer. A read that
 * the channel does not retry ([SingleAttempt]) is then sent once more, at once. Nothing else is: not an answer of the server,
 * not a time out, not a failure on a new connection.
 */
private class ClosedConnectionInterceptor : Interceptor {
    override fun intercept(chain: Interceptor.Chain): Response {
        val request = chain.request()
        if (request.method != "GET" || request.tag(SingleAttempt::class.java) == null) return chain.proceed(request)

        val reused = ReusedMarker()
        val marked = request.newBuilder().tag(ReusedMarker::class.java, reused).build()
        return try {
            chain.proceed(marked)
        } catch (e: IOException) {
            // `java.net.ProtocolException` is an answer that cannot be read, so something did arrive.
            if (!reused.get() || chain.isCanceled() || e is InterruptedIOException || e is java.net.ProtocolException) throw e
            chain.proceed(request)
        }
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
