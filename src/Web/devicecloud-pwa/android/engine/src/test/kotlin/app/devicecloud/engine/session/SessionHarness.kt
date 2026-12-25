package app.devicecloud.engine.session

import app.devicecloud.engine.http.AgentIdentity
import app.devicecloud.engine.http.FakeServer
import app.devicecloud.engine.http.ServerAddresses
import app.devicecloud.engine.http.VirtualClock
import app.devicecloud.engine.platform.CredentialKeyUnusable
import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.IndexEntry
import app.devicecloud.engine.platform.IndexState
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.platform.StatusNote
import app.devicecloud.engine.platform.StoredCredential
import app.devicecloud.engine.platform.fakes.FakeEngineClock
import app.devicecloud.engine.platform.fakes.InMemoryCredentialStore
import app.devicecloud.engine.platform.fakes.InMemoryEngineStateStore
import java.io.IOException
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.URLDecoder
import java.time.Instant
import java.util.concurrent.ConcurrentLinkedQueue
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread
import kotlin.time.Duration
import kotlin.time.Duration.Companion.seconds
import kotlin.time.toJavaDuration
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.runBlocking
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.RecordedRequest
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.rules.ExternalResource

/** The platform store, with the failures a test asks for. */
class FlakyCredentialStore : CredentialStore {
    val real = InMemoryCredentialStore()
    var failingSaves = 0
    var failingLoads = 0
    var saves = 0
    var deletes = 0

    override suspend fun load(): StoredCredential? {
        if (failingLoads > 0) {
            failingLoads--
            throw IllegalStateException("keystore busy")
        }
        return real.load()
    }

    /** Saves fail with [CredentialKeyUnusable] while there is a stored credential. */
    var unusableKey = false
    var afterSave: () -> Unit = {}

    override suspend fun save(credential: StoredCredential) {
        if (unusableKey && real.load() != null) throw CredentialKeyUnusable()
        saves++
        if (failingSaves > 0) {
            failingSaves--
            throw IllegalStateException("disk full")
        }
        real.save(credential)
        afterSave()
    }

    override suspend fun delete() {
        unusableKey = false
        deletes++
        real.delete()
    }

    fun refreshToken(): String? = runBlocking { runCatching { real.load()?.refreshToken }.getOrNull() }
}

fun RecordedRequest.form(body: String): Map<String, String> = body.split('&').filter { '=' in it }.associate {
    URLDecoder.decode(it.substringBefore('='), "UTF-8") to URLDecoder.decode(it.substringAfter('='), "UTF-8")
}

/** A server that links, rotates refresh tokens and unlinks; a test queues the answers that go wrong. */
/** A state database whose disk can fill up: every write of the settings and notes fails while [full] says so. */
class FullableStateStore(private val real: EngineStateStore, private val full: () -> Boolean) : EngineStateStore {
    override suspend fun <T> transaction(block: StateTransaction.() -> T): T = real.transaction {
        val inner = this
        object : StateTransaction by inner {
            private fun check() {
                if (full()) throw IOException("disk full")
            }

            override fun putConfig(key: String, value: String?) = check().also { inner.putConfig(key, value) }

            override fun putStatusNote(note: StatusNote) = check().also { inner.putStatusNote(note) }

            override fun deleteStatusNote(code: String) = check().also { inner.deleteStatusNote(code) }
        }.block()
    }
}

/** Stands in front of the server so that a test can cut the network itself: while down, nothing connects. */
class Relay(private val target: Int) : AutoCloseable {
    private var listener = ServerSocket(0, 50, InetAddress.getByName("127.0.0.1"))
    val port = listener.localPort
    val url get() = "http://127.0.0.1:$port"
    private val open = mutableListOf<Socket>()
    private var acceptor = accept(listener)

    private fun accept(server: ServerSocket) = thread(isDaemon = true) {
        while (!server.isClosed) {
            val client = runCatching { server.accept() }.getOrNull() ?: break
            val upstream = Socket("127.0.0.1", target)
            synchronized(open) { open += listOf(client, upstream) }
            pipe(client, upstream)
            pipe(upstream, client)
        }
    }

    private fun pipe(from: Socket, to: Socket) = thread(isDaemon = true) {
        runCatching { from.getInputStream().copyTo(to.getOutputStream()) }
        runCatching { to.close() }
        runCatching { from.close() }
    }

    fun down() {
        listener.close()
        // The socket keeps listening until the thread blocked in accept() has left it: a connection made before that gets in.
        acceptor.join()
        synchronized(open) {
            open.forEach { runCatching { it.close() } }
            open.clear()
        }
    }

    fun up() {
        listener = ServerSocket(port, 50, InetAddress.getByName("127.0.0.1"))
        acceptor = accept(listener)
    }

    override fun close() = down()
}

class SessionHarness : ExternalResource() {
    /** Something of the account in the index, to see whether it survives. */
    fun indexOne() = runBlocking {
        db.transaction {
            val at = Instant.parse("2026-03-04T05:06:07Z")
            putIndexEntry(IndexEntry("job", "photos", "a.jpg", 10, at, "ab".repeat(32), IndexState.Confirmed, null, "scan-1", at, null))
        }
    }

    fun indexed() = runBlocking { db.transaction { indexEntries("job", "photos", null, 10) } }.size

    val wire = VirtualClock()
    val clock = FakeEngineClock()
    val store = FlakyCredentialStore()
    var db = InMemoryEngineStateStore()
        private set

    /** `state.db` was found corrupt and made again: what it held is gone (app-android.md §6). */
    fun rebuildState() {
        db = InMemoryEngineStateStore()
    }

    fun confirmed(): Boolean? = runBlocking { store.real.load()?.confirmed }
    val log = ConcurrentLinkedQueue<String>()
    val server = FakeServer(wire)

    val probeAnswers = ConcurrentLinkedQueue<() -> MockResponse>()
    val tokenAnswers = ConcurrentLinkedQueue<() -> MockResponse>()
    val unlinkAnswers = ConcurrentLinkedQueue<() -> MockResponse>()
    val apiAnswers = ConcurrentLinkedQueue<() -> MockResponse>()
    var diskFull = false
    var deviceId = "device-1"
    private var issued = 0

    /** The waits the session asks for between two attempts to save; each one ends when [release] is called. */
    val pauses = ConcurrentLinkedQueue<Duration>()
    private val gate = Channel<Unit>(Channel.UNLIMITED)

    init {
        wire.onSleep = { clock.advance(it.toJavaDuration()) }
        server.fallback = { request ->
            val path = request.path!!
            when {
                path.startsWith("/.well-known/") -> probeAnswers.poll()?.invoke() ?: ok("""{"issuer":"fake"}""")
                path == "/connect/token" -> tokenAnswers.poll()?.invoke() ?: tokens()
                path == "/api/devices/me/unlink" -> unlinkAnswers.poll()?.invoke() ?: MockResponse().setResponseCode(204)
                else -> apiAnswers.poll()?.invoke() ?: ok("{}")
            }
        }
    }

    @Synchronized
    fun tokens(): MockResponse {
        issued++
        return ok(
            JSONObject()
                .put("access_token", "access-$issued").put("refresh_token", "refresh-$issued")
                .put("expires_in", 3600).put("token_type", "Bearer").put("device_id", deviceId)
                .put("dc_owner_user_name", "lucia").put("dc_owner_display_name", "Lucía").toString(),
        )
    }

    fun ok(body: String) = MockResponse().setBody(body)

    fun status(code: Int, body: String = "{}") = MockResponse().setResponseCode(code).setBody(body)

    fun oauthError(error: String) = status(400, """{"error":"$error"}""")

    /** Arrives after the token timeout of the tests. */
    fun tooLate() = tokens().setHeadersDelay(2, TimeUnit.SECONDS)

    fun session(primary: String = server.url) = DeviceSession(
        ServerAddresses(primary, null, allowLoopbackHttp = true),
        AgentIdentity("1.0.0", "arm64-v8a"),
        store,
        FullableStateStore(db) { diskFull },
        clock,
        { log += it },
        wire,
        SessionTimeouts(token = 1.seconds, link = 1.seconds),
        { pauses += it; gate.receive() },
    )

    fun release() {
        gate.trySend(Unit)
    }

    /** A session that is linked and confirmed: it holds `access-1` and `refresh-1`. */
    fun linked(): DeviceSession {
        val session = session()
        runBlocking {
            session.link("CODE-1234", "Pixel de Lucía")
            session.confirmLink()
        }
        assertEquals(SessionState.Active, state(session))
        return session
    }

    fun state(session: DeviceSession): SessionState = runBlocking { session.status().state }

    fun arrivals(path: String) = synchronized(server.arrivals) { server.arrivals.filter { it.request.path!!.startsWith(path) } }

    fun presented(): List<String?> = arrivals("/connect/token").map { it.request.form(it.body) }
        .filter { it["grant_type"] == "refresh_token" }.map { it["refresh_token"] }

    fun requests() = synchronized(server.arrivals) { server.arrivals.size }

    fun await(what: String, condition: () -> Boolean) {
        val end = System.nanoTime() + 5.seconds.inWholeNanoseconds
        while (!condition()) {
            if (System.nanoTime() > end) throw AssertionError("Never happened: $what")
            Thread.onSpinWait()
        }
    }

    override fun after() = server.close()
}
