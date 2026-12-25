package app.devicecloud.engine.http

import app.devicecloud.engine.protocol.v1.ProtocolException
import java.io.IOException
import java.net.ServerSocket
import java.time.Instant
import java.util.concurrent.ConcurrentLinkedQueue
import kotlin.time.Duration
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.mockwebserver.Dispatcher
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okhttp3.mockwebserver.RecordedRequest
import okhttp3.mockwebserver.SocketPolicy
import org.junit.Assert.assertEquals
import org.junit.rules.ExternalResource

/** Time only moves when the channel sleeps. */
class VirtualClock : ChannelClock {
    var time = Duration.ZERO
    val sleeps = mutableListOf<Duration>()
    var onSleep: (Duration) -> Unit = {}

    override fun elapsed() = time

    override fun now(): Instant = Instant.parse("2026-11-20T10:00:00Z").plusMillis(time.inWholeMilliseconds)

    override fun sleep(duration: Duration, isCancelled: () -> Boolean) {
        sleeps += duration
        time += duration
        onSleep(duration)
    }
}

class FakeSession : SessionTokens {
    var token = "access-1"
    var renewable = true
    val refreshed = mutableListOf<String>()

    var broken: IOException? = null
    var reads = 0

    override fun accessToken(): String {
        reads++
        broken?.let { throw it }
        return token
    }

    override fun refreshAccessToken(rejected: String): String? {
        refreshed += rejected
        broken?.let { throw it }
        if (!renewable) return null
        token = "access-${refreshed.size + 1}"
        return token
    }
}

data class Arrival(val request: RecordedRequest, val body: String, val at: Duration)

/** A fake server that remembers what arrived and when; answers are queued, then the fallback. */
class FakeServer(private val clock: VirtualClock) {
    private val server = MockWebServer()
    private val answers = ConcurrentLinkedQueue<MockResponse>()
    var fallback: (RecordedRequest) -> MockResponse = { MockResponse().setBody("{}") }
    val arrivals = mutableListOf<Arrival>()

    init {
        server.dispatcher = object : Dispatcher() {
            override fun dispatch(request: RecordedRequest): MockResponse {
                synchronized(arrivals) { arrivals += Arrival(request, request.body.clone().readUtf8(), clock.time) }
                return answers.poll() ?: fallback(request)
            }
        }
        server.start()
    }

    val url get() = "http://127.0.0.1:${server.port}/"

    fun answer(code: Int, body: String = "{}", vararg headers: Pair<String, String>) {
        answers += MockResponse().setResponseCode(code).setBody(body).also { r -> headers.forEach { r.addHeader(it.first, it.second) } }
    }

    fun dropAfterRequest() {
        answers += MockResponse().setSocketPolicy(SocketPolicy.DISCONNECT_AFTER_REQUEST)
    }

    fun close() = server.shutdown()
}

class ChannelHarness : ExternalResource() {
    val clock = VirtualClock()
    val session = FakeSession()
    val log = mutableListOf<String>()
    private val servers = mutableListOf<FakeServer>()
    val server by lazy { newServer() }
    val channel by lazy { channelTo(server.url) }

    fun newServer() = FakeServer(clock).also { servers += it }

    fun channelTo(primary: String, alternative: String? = null) = HttpChannel(
        ServerAddresses(primary, alternative, allowLoopbackHttp = true),
        AgentIdentity("1.0.0", "arm64-v8a"),
        session,
        { synchronized(log) { log += it } },
        clock,
        { 0.5 },
    )

    /** A loopback URL where nothing listens. */
    fun deadUrl(): String = "http://127.0.0.1:${ServerSocket(0).use { it.localPort }}/"

    override fun after() = servers.forEach { it.close() }
}

val JSON = "application/json".toMediaType()

fun HttpChannel.send(method: String, route: String, body: String? = null): Int {
    val content = body?.toRequestBody(JSON) ?: if (method in listOf("POST", "PATCH")) "".toRequestBody() else null
    return client.newCall(Request.Builder().url(url(route)).method(method, content).build()).execute().use { it.code }
}

fun HttpChannel.get(route: String) = send("GET", route)

/** The status, or the failure, so that a test that expects an answer fails by assertion. */
fun HttpChannel.outcome(method: String, route: String): Any = runCatching<Any> { send(method, route) }.getOrElse { it }

/** The `ProtocolException` of a request that must fail with one. */
fun HttpChannel.fails(method: String, route: String, body: String? = null): ProtocolException {
    val outcome = runCatching { send(method, route, body) }
    return outcome.exceptionOrNull() as? ProtocolException
        ?: throw AssertionError("$method $route: expected a ProtocolException, got ${outcome.exceptionOrNull() ?: outcome.getOrNull()}")
}

/** A request that must fail on the network. */
fun HttpChannel.breaks(method: String, route: String) {
    val outcome = runCatching { send(method, route) }
    assertEquals("$method $route must fail", true, outcome.isFailure)
}
