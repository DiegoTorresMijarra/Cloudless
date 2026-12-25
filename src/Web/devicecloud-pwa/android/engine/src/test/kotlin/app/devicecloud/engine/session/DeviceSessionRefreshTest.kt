package app.devicecloud.engine.session

import app.devicecloud.engine.alert.AlertRules
import app.devicecloud.engine.http.get
import app.devicecloud.engine.platform.StoredCredential
import java.net.ServerSocket
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import kotlin.time.Duration.Companion.minutes
import kotlin.time.Duration.Companion.seconds
import kotlin.time.toJavaDuration
import kotlinx.coroutines.runBlocking
import okhttp3.mockwebserver.SocketPolicy
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class DeviceSessionRefreshTest {
    @get:Rule
    val h = SessionHarness()

    private fun failure(block: () -> Unit): Throwable? = runCatching { block() }.exceptionOrNull()

    private fun token(session: DeviceSession): Any = runCatching<Any> { session.accessToken() }.getOrElse { it }

    /** The token of a session is renewed when less than a third of its hour is left. */
    private fun expire() = h.clock.advance(41.minutes.toJavaDuration())

    @Test
    fun `with an expired token a closed channel still asks for the catalog and for the Jobs`() {
        val session = h.linked()
        h.apiAnswers += { h.status(426, """{"code":"protocol_unsupported"}""") }
        failure { session.channel.get("api/backup/device/jobs") }

        expire()
        assertEquals(200, runCatching<Any> { session.channel.get("api/agent-releases") }.getOrElse { it })
        expire()
        assertEquals(200, runCatching<Any> { session.channel.get("api/backup/device/jobs") }.getOrElse { it })

        // The continuation: the accepted query opened the channel for the rest.
        assertEquals(200, runCatching<Any> { session.channel.get("api/backup/runs") }.getOrElse { it })
        assertEquals(2, h.presented().size)
    }

    @Test
    fun `the probe of the server does not take back the note of an app that is refused`() {
        val session = h.linked()
        h.apiAnswers += { h.status(426, """{"code":"protocol_unsupported"}""") }
        failure { session.channel.get("api/backup/device/jobs") }
        fun refused() = runBlocking { h.db.transaction { statusNotes().any { it.key == AlertRules.PROTOCOL_NOTE } } }
        assertTrue(refused())

        // The next process: its token is renewed, which asks the server who it is first.
        expire()
        assertEquals("access-2", token(h.session()))

        assertTrue("The note was taken back", refused())
    }

    @Test
    fun `the token is renewed when less than a third of its life is left and saved before it is given`() {
        val session = h.linked()
        h.clock.advance(39.minutes.toJavaDuration())
        assertEquals("access-1", token(session))
        assertEquals(emptyList<String>(), h.presented())

        h.clock.advance(2.minutes.toJavaDuration())

        assertEquals("access-2", token(session))
        assertEquals("refresh-2", h.store.refreshToken())
        assertEquals(listOf("refresh-1"), h.presented())
    }

    @Test
    fun `threads with the same 401 cause one refresh and a late one gets the new token`() {
        val session = h.linked()
        h.tokenAnswers += { h.tokens().setHeadersDelay(200, TimeUnit.MILLISECONDS) }
        val pool = Executors.newFixedThreadPool(8)

        val tokens = (1..8).map { pool.submit<String?> { session.refreshAccessToken("access-1") } }.map { it.get(10, TimeUnit.SECONDS) }
        pool.shutdown()

        assertEquals(List(8) { "access-2" }, tokens)
        assertEquals("access-2", session.refreshAccessToken("access-1"))
        assertEquals(listOf("refresh-1"), h.presented())
    }

    @Test
    fun `a 401 refreshes once and the request is sent again with the new token`() {
        val session = h.linked()
        h.apiAnswers += { h.status(401) }

        assertEquals(200, runCatching<Any> { session.channel.get("api/backup/jobs") }.getOrElse { it })
        assertEquals(listOf("Bearer access-1", "Bearer access-2"), h.arrivals("/api/backup").map { it.request.getHeader("Authorization") })
        assertEquals(SessionState.Active, h.state(session))
    }

    @Test
    fun `a 401 after a good refresh needs a new link and nothing else is sent`() {
        val session = h.linked()
        h.apiAnswers.addAll(List(2) { { h.status(401) } })

        failure { session.channel.get("api/backup/jobs") }

        assertEquals(SessionState.RelinkRequired, h.state(session))
        val sent = h.requests()
        assertTrue(token(session) is RelinkRequired)
        assertEquals(sent, h.requests())
    }

    @Test
    fun `invalid_grant needs a new link and there is no loop`() {
        val session = h.linked()
        h.tokenAnswers += { h.oauthError("invalid_grant") }
        expire()

        assertTrue(token(session) is RelinkRequired)
        val sent = h.requests()
        assertTrue(token(session) is RelinkRequired)
        assertNull(session.refreshAccessToken("access-1"))
        assertEquals(sent, h.requests())
        assertEquals(SessionState.RelinkRequired, h.state(h.session()))
    }

    @Test
    fun `a lost answer is retried with the same token within the grace and the late one is dropped`() {
        val session = h.linked()
        h.tokenAnswers += { h.tooLate() }
        expire()

        assertEquals("access-3", token(session))

        assertEquals(listOf("refresh-1", "refresh-1"), h.presented())
        assertEquals("refresh-3", h.store.refreshToken())
        assertEquals("access-3", token(session))
        assertEquals(SessionState.Active, h.state(session))
    }

    @Test
    fun `no more than two retries go within the grace and the next attempt waits for it to pass`() {
        val session = h.linked()
        h.tokenAnswers.addAll(List(3) { { h.tooLate() } })
        expire()

        assertTrue(token(session) is TokenAnswerLost)
        assertTrue(token(session) is TokenAnswerLost)
        assertEquals(List(3) { "refresh-1" }, h.presented())

        h.clock.advance(11.seconds.toJavaDuration())
        assertTrue(token(session) is String)
        assertEquals(List(4) { "refresh-1" }, h.presented())
    }

    @Test
    fun `the grace is measured with the elapsed time of the device`() {
        val session = h.linked()
        h.tokenAnswers += {
            h.clock.advance(10.seconds.toJavaDuration())
            h.status(502)
        }
        expire()

        assertTrue(token(session) is TokenAnswerLost)
        assertEquals(listOf("refresh-1"), h.presented())
    }

    @Test
    fun `a server that cannot be reached or a captive portal does not spend the refresh`() {
        val session = h.linked()
        expire()
        for (answer in listOf({ h.ok("<html>portal</html>") }, { h.ok("{}") })) {
            h.probeAnswers += answer

            assertTrue(token(session) is java.io.IOException)
            assertEquals(emptyList<String>(), h.presented())
            assertEquals(SessionState.Active, h.state(session))
        }
        assertEquals("access-2", token(session))
    }

    @Test
    fun `a 5xx, a 429 or a page instead of tokens never unlinks`() {
        val session = h.linked()
        expire()
        for (answer in listOf({ h.status(500) }, { h.status(429) }, { h.status(503) }, { h.ok("<html>portal</html>") })) {
            h.tokenAnswers.addAll(List(3) { answer })

            assertTrue(token(session) is java.io.IOException)
            assertEquals(SessionState.Active, h.state(session))
            h.tokenAnswers.clear()
            h.clock.advance(11.seconds.toJavaDuration())
        }
        assertEquals("refresh-1", h.store.refreshToken())
        assertTrue(token(session) is String)
    }

    @Test
    fun `dying before the refresh is sent keeps the token`() {
        val session = h.linked()
        expire()
        h.probeAnswers += { h.status(503).setSocketPolicy(SocketPolicy.DISCONNECT_AFTER_REQUEST) }
        h.probeAnswers.addAll(List(10) { { h.status(503) } })
        assertTrue(token(session) is java.io.IOException)
        h.probeAnswers.clear()

        assertEquals("access-2", token(h.session()))
        assertEquals(listOf("refresh-1"), h.presented())
    }

    @Test
    fun `dying after sending, or between receiving and saving, presents the old token and needs a new link`() {
        for (death in listOf("sent", "received")) {
            val session = h.linked()
            expire()
            if (death == "sent") h.tokenAnswers.addAll(List(3) { { h.status(502) } }) else h.store.failingSaves = 1
            val old = h.store.refreshToken()
            assertTrue(token(session) is java.io.IOException)

            // The process dies here: a new one has only what was saved, and the grace is over.
            h.tokenAnswers.clear()
            h.tokenAnswers += { h.oauthError("invalid_grant") }
            val restarted = h.session()
            assertTrue(token(restarted) is RelinkRequired)

            assertEquals(old, h.presented().last())
            assertEquals(SessionState.RelinkRequired, h.state(restarted))
            runBlocking { restarted.unlink(UnlinkMode.Local) }
        }
    }

    @Test
    fun `a token that cannot be saved stays in memory, nothing else is sent and saving is retried`() {
        val session = h.linked()
        expire()
        h.store.failingSaves = 3

        assertTrue(token(session) is CredentialNotPersisted)
        val sent = h.requests()
        assertTrue(token(session) is CredentialNotPersisted)
        assertEquals(SessionState.CredentialNotPersisted, h.state(session))
        assertEquals("refresh-1", h.store.refreshToken())

        for (attempt in 1..3) {
            h.await("pause $attempt") { h.pauses.size == attempt }
            h.release()
        }
        h.await("saved") { h.store.refreshToken() == "refresh-2" && h.state(session) == SessionState.Active }

        assertEquals(listOf(1.seconds, 2.seconds, 4.seconds), h.pauses.toList())
        assertEquals("access-2", token(session))
        assertEquals(sent, h.requests())
        assertEquals(emptyList<Any>(), runBlocking { h.db.transaction { statusNotes() } })
    }

    @Test
    fun `an unreadable credential is deleted and needs a new link without any request`() {
        h.linked()
        h.store.real.unreadable = true
        val session = h.session()
        val sent = h.requests()
        val deletes = h.store.deletes

        assertTrue(token(session) is RelinkRequired)

        assertEquals(SessionState.RelinkRequired, h.state(session))
        assertEquals(deletes + 1, h.store.deletes)
        assertEquals(sent, h.requests())
    }

    @Test
    fun `other failures to read are transient, and after several in a row a new link is offered`() {
        h.linked()
        val session = h.session()
        val deletes = h.store.deletes
        h.store.failingLoads = 3

        assertTrue(token(session) is CredentialNotLoaded)
        assertTrue(token(session) is CredentialNotLoaded)
        assertTrue(token(session) is CredentialNotLoaded)
        h.store.failingLoads = 1
        assertEquals(SessionState.CredentialUnreadable, h.state(session))

        assertEquals("access-2", token(session))
        assertEquals(SessionState.Active, h.state(session))
        assertEquals(deletes, h.store.deletes)
    }
}
