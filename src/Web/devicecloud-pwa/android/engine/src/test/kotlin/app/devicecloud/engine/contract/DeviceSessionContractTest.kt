package app.devicecloud.engine.contract

import app.devicecloud.engine.http.AgentIdentity
import app.devicecloud.engine.http.ServerAddresses
import app.devicecloud.engine.platform.fakes.FakeEngineClock
import app.devicecloud.engine.platform.fakes.InMemoryCredentialStore
import app.devicecloud.engine.platform.fakes.InMemoryEngineStateStore
import app.devicecloud.engine.session.CredentialNotPersisted
import app.devicecloud.engine.session.DeviceSession
import app.devicecloud.engine.session.confirmLink
import app.devicecloud.engine.session.RelinkRequired
import app.devicecloud.engine.session.SessionState
import app.devicecloud.engine.session.UnlinkMode
import kotlinx.coroutines.runBlocking
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.mockwebserver.Dispatcher
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okhttp3.mockwebserver.RecordedRequest
import okhttp3.mockwebserver.SocketPolicy
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/** `DeviceSession` against the real server: the grants, the rotation with its grace and the two ways to unlink. */
class DeviceSessionContractTest {
    /** Passes everything to the real server, and can lose the answer to a refresh it has already made. */
    private class LossyProxy : AutoCloseable {
        var lostRefreshes = 0
        var refreshes = 0
        private val http = OkHttpClient.Builder().followRedirects(false).build()
        private val server = MockWebServer()

        init {
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse = forward(request)
            }
            server.start()
        }

        val url: String get() = server.url("/").toString()

        @Synchronized
        private fun forward(request: RecordedRequest): MockResponse {
            val body = request.body.readByteArray()
            val headers = request.headers.newBuilder().removeAll("Host").removeAll("Content-Length").build()
            val hasBody = request.method !in listOf("GET", "HEAD")
            val sent = Request.Builder()
                .url(RealServer.url + request.path!!)
                .headers(headers)
                .method(request.method!!, if (hasBody) body.toRequestBody() else null)
                .build()
            http.newCall(sent).execute().use { response ->
                if ("grant_type=refresh_token" in String(body)) {
                    refreshes++
                    if (lostRefreshes > 0) {
                        lostRefreshes--
                        return MockResponse().setSocketPolicy(SocketPolicy.DISCONNECT_AFTER_REQUEST)
                    }
                }
                val kept = response.headers.newBuilder().removeAll("Content-Length").removeAll("Transfer-Encoding").build()
                return MockResponse().setResponseCode(response.code).setHeaders(kept).setBody(response.body.string())
            }
        }

        override fun close() = server.shutdown()
    }

    private val proxy = LossyProxy()
    private val store = InMemoryCredentialStore()
    private val db = InMemoryEngineStateStore()
    private val clock = FakeEngineClock()

    private fun session() = DeviceSession(
        ServerAddresses(proxy.url, null, allowLoopbackHttp = true),
        AgentIdentity("1.0.0", "arm64-v8a"),
        store,
        db,
        clock,
    )

    private fun DeviceSession.link(deviceId: String? = null): String = runBlocking {
        link(RealServer.linkCode(deviceId), "contract-session").deviceId
    }

    private fun DeviceSession.state() = runBlocking { status().state }

    private fun linked(): Pair<DeviceSession, String> {
        val session = session()
        val id = session.link()
        runBlocking { session.confirmLink() }
        return session to id
    }

    private fun DeviceSession.refreshed(): String {
        val old = accessToken()
        val new = checkNotNull(refreshAccessToken(old))
        assertNotEquals(old, new)
        return new
    }

    @After
    fun close() = proxy.close()

    @Test
    fun `The owner account links, the user confirms and the token rotates`() {
        val session = session()
        val id = session.link()
        val status = runBlocking { session.status() }
        assertEquals(SessionState.LinkPendingConfirmation, status.state)
        assertEquals("contract-root", status.account?.ownerUserName)
        runBlocking { session.confirmLink() }

        session.refreshed()
        session.refreshed()

        assertEquals(SessionState.Active, session.state())
        assertEquals("active", RealServer.deviceStatus(id))
    }

    @Test
    fun `A lost answer is asked again with the same token inside the grace`() {
        val (session, _) = linked()
        session.accessToken()
        proxy.lostRefreshes = 1

        session.refreshed()
        session.refreshed()

        assertEquals(SessionState.Active, session.state())
        assertEquals(3, proxy.refreshes)
    }

    @Test
    fun `A process that dies before saving presents the old token inside the grace and goes on`() {
        val (session, _) = linked()
        val access = session.accessToken()
        store.failNextSave = true
        assertTrue(runCatching { session.refreshAccessToken(access) }.exceptionOrNull() is CredentialNotPersisted)

        val restarted = session()

        restarted.refreshed()
        assertEquals(SessionState.Active, restarted.state())
    }

    @Test
    fun `Unlinking to link again keeps the Device`() {
        val (session, id) = linked()

        runBlocking { session.unlink(UnlinkMode.Relink) }

        assertEquals(SessionState.None, session.state())
        assertEquals("relink_required", RealServer.deviceStatus(id))
        assertEquals(id, session.link(deviceId = id))
        runBlocking { session.confirmLink() }
        session.refreshed()
        assertEquals("active", RealServer.deviceStatus(id))
    }

    @Test
    fun `A Device that was unlinked from somewhere else needs a new link, and only the web can revoke it`() {
        val (session, id) = linked()
        val copy = InMemoryCredentialStore()
        runBlocking { copy.save(checkNotNull(store.load())) }
        runBlocking { session.unlink(UnlinkMode.Relink) }
        runBlocking { store.save(checkNotNull(copy.load())) }

        val other = session()
        assertTrue(runCatching { other.accessToken() }.isFailure)
        assertEquals(SessionState.RelinkRequired, other.state())
        // The dead token is not presented again: revoking is refused and unlinking only cleans what is local.
        assertTrue(runCatching { runBlocking { other.unlink(UnlinkMode.Revoke) } }.exceptionOrNull() is RelinkRequired)
        assertEquals(SessionState.RelinkRequired, other.state())
        runBlocking { other.unlink(UnlinkMode.Relink) }

        assertEquals(SessionState.None, other.state())
        assertEquals("relink_required", RealServer.deviceStatus(id))
    }

    @Test
    fun `Unlinking with revoke revokes the Device`() {
        val (session, id) = linked()

        runBlocking { session.unlink(UnlinkMode.Revoke) }

        assertEquals("revoked", RealServer.deviceStatus(id))
    }

    @Test
    fun `Rejecting the link revokes it`() {
        val session = session()
        val id = session.link()

        assertTrue(runBlocking { session.rejectLink() })

        assertEquals("revoked", RealServer.deviceStatus(id))
    }
}
