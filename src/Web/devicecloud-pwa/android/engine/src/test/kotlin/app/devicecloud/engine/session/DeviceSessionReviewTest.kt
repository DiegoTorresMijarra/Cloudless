package app.devicecloud.engine.session

import java.io.IOException
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import kotlin.time.Duration.Companion.milliseconds
import kotlin.time.Duration.Companion.seconds
import kotlin.time.toJavaDuration
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

/** The cases found by the review of the session (issue 0229). */
class DeviceSessionReviewTest {
    @get:Rule
    val h = SessionHarness()

    private fun failure(block: () -> Unit): Throwable? = runCatching { block() }.exceptionOrNull()

    private fun link(session: DeviceSession) = runBlocking { session.link("CODE-1234", "phone") }

    private fun config(key: String) = runBlocking { h.db.transaction { config(key) } }

    private fun put(key: String, value: String?) = runBlocking { h.db.transaction { putConfig(key, value) } }

    private fun expire() = h.clock.advance(java.time.Duration.ofMinutes(41))

    private fun forceRelink(session: DeviceSession) {
        h.tokenAnswers += { h.oauthError("invalid_grant") }
        assertNull(session.refreshAccessToken("access-1"))
        assertEquals(SessionState.RelinkRequired, h.state(session))
    }

    // 1. A full disk must not lose a rotated token.

    @Test
    fun `a rotated token is kept and saved although the note cannot be written`() {
        val session = h.linked()
        h.diskFull = true
        h.store.failingSaves = 2

        val error = failure { session.refreshAccessToken("access-1") }

        assertTrue("$error", error is CredentialNotPersisted)
        assertEquals(SessionState.CredentialNotPersisted, h.state(session))
        h.await("first wait") { h.pauses.size == 1 }
        h.release()
        h.await("second wait") { h.pauses.size == 2 }
        h.release()
        h.await("saved") { h.store.refreshToken() == "refresh-2" && h.state(session) == SessionState.Active }
        assertEquals("access-2", session.accessToken())
    }

    // 2 and 3. A state made again must not keep the data of another account.

    @Test
    fun `a rebuilt state records the Device of the index when the confirmed credential is loaded`() {
        h.linked()
        h.rebuildState()

        h.session().accessToken()

        assertEquals("device-1", config("session.index_device_id"))
    }

    @Test
    fun `an index of an unknown Device is dropped when a link is confirmed`() {
        val session = h.session()
        link(session)
        h.indexOne()

        runBlocking { session.confirmLink() }

        assertEquals(0, h.indexed())
    }

    @Test
    fun `the names of another account are never shown for the Device of the credential`() {
        val session = h.session()
        link(session)
        put("session.device_id", "device-0")
        put("session.owner_user_name", "other")
        put("session.owner_display_name", "Other")
        put("session.phase", "link_outcome_unknown")

        val expected = LinkedAccount("device-1", null, null)
        assertEquals(expected, runBlocking { h.session().status().account })
        runBlocking { h.session().confirmLink() }
        assertEquals(expected, runBlocking { h.session().status().account })
    }

    // 4. The retries of the grace.

    @Test
    fun `the retries inside the grace are spread over it`() {
        val session = h.linked()
        h.tokenAnswers.addAll(List(2) { { h.status(502) } })

        assertEquals("access-2", session.refreshAccessToken("access-1"))

        assertEquals(listOf(3.seconds, 3500.milliseconds), h.wire.sleeps)
    }

    @Test
    fun `a retry that never left is not counted`() {
        val relay = Relay(h.server.url.substringAfterLast(':').trimEnd('/').toInt())
        relay.use {
            h.linked()
            val session = h.session(primary = relay.url)
            // Closed by the answer, so that the retry has to connect again and finds nobody.
            h.tokenAnswers += { h.status(502).addHeader("Connection", "close") }
            h.wire.onSleep = {
                h.clock.advance(it.toJavaDuration())
                relay.down()
            }
            assertTrue(failure { session.refreshAccessToken("access-1") } is IOException)
            relay.up()
            h.wire.onSleep = { h.clock.advance(it.toJavaDuration()) }
            h.tokenAnswers += { h.status(502) }

            assertEquals("access-2", session.refreshAccessToken("access-1"))
        }
    }

    @Test
    fun `a 429 or a 503 with Retry-After inside the grace are waited for and not counted`() {
        val session = h.linked()
        h.tokenAnswers += { h.status(502) }
        h.tokenAnswers += { h.status(429).addHeader("Retry-After", "1") }
        h.tokenAnswers += { h.status(503).addHeader("Retry-After", "1") }
        h.tokenAnswers += { h.status(502) }

        assertEquals("access-2", session.refreshAccessToken("access-1"))
    }

    // 5. Linking never loses a credential that works.

    @Test
    fun `a link with no answer does not block a credential that was still alive`() {
        h.linked()
        val session = h.session()
        h.store.failingLoads = 3
        repeat(3) { failure { session.accessToken() } }
        h.tokenAnswers += { h.status(502) }
        assertTrue(failure { link(session) } is LinkOutcomeUnknown)

        assertEquals("access-2", session.accessToken())
    }

    @Test
    fun `a link with no answer keeps a revoked credential unused`() {
        val session = h.linked()
        forceRelink(session)
        h.tokenAnswers += { h.status(502) }
        assertTrue(failure { link(session) } is LinkOutcomeUnknown)

        val error = failure { h.session().accessToken() }

        assertTrue("$error", error is NotLinked)
        assertEquals(listOf("refresh-1"), h.presented())
    }

    @Test
    fun `a link that cannot be saved keeps the stored credential`() {
        val session = h.linked()
        forceRelink(session)
        h.store.failingSaves = 1

        val error = failure { link(session) }

        assertTrue("$error", error is CredentialNotPersisted)
        assertEquals("refresh-1", h.store.refreshToken())
        assertEquals(0, h.store.deletes)
    }

    @Test
    fun `an unusable key is replaced so that the Device can be linked again`() {
        val session = h.linked()
        forceRelink(session)
        h.store.unusableKey = true

        link(session)

        assertEquals("refresh-2", h.store.refreshToken())
    }

    @Test
    fun `a state that cannot be written after saving keeps the new credential`() {
        val session = h.session()
        h.store.afterSave = { h.diskFull = true }

        link(session)

        assertEquals("refresh-1", h.store.refreshToken())
        assertEquals(SessionState.LinkPendingConfirmation, h.state(session))
        h.diskFull = false
        h.store.afterSave = {}
        runBlocking { session.confirmLink() }
        assertEquals(SessionState.Active, h.state(session))
    }

    // 6. Unlinking forgets the data of the account, not the settings of the app.

    @Test
    fun `unlinking keeps the addresses of the server and the generation of the index`() {
        val session = h.linked()
        val kept = mapOf("serverUrls" to "[\"https://nas\"]", "appOrigin" to "https://nas", "indexGeneration" to "3")
        kept.forEach { (key, value) -> put(key, value) }
        put("deviceId", "device-1")
        h.indexOne()

        runBlocking { session.unlink(UnlinkMode.Local) }

        assertEquals(kept, kept.keys.associateWith { config(it) })
        assertNull(config("deviceId"))
        assertNull(config("session.device_id"))
        assertNull(config("session.index_device_id"))
        assertEquals(0, h.indexed())
    }

    // 10. One refresh at a time in the whole process.

    @Test
    fun `two sessions of the process do not present the same token at once`() {
        val a = h.linked()
        val b = h.session()
        h.tokenAnswers += { h.tokens().setHeadersDelay(300, TimeUnit.MILLISECONDS) }
        val pool = Executors.newSingleThreadExecutor()
        val first = pool.submit<String?> { a.refreshAccessToken("access-1") }
        h.await("first refresh") { h.presented().size == 1 }

        b.accessToken()

        first.get(10, TimeUnit.SECONDS)
        pool.shutdown()
        assertEquals(listOf("refresh-1", "refresh-2"), h.presented())
    }

    // 11. A dead token is not presented when unlinking.

    @Test
    fun `unlinking a Device that has to be linked again never presents the dead token`() {
        val session = h.linked()
        forceRelink(session)

        val revoking = failure { runBlocking { session.unlink(UnlinkMode.Revoke) } }
        assertTrue("$revoking", revoking is RelinkRequired)
        assertEquals("refresh-1", h.store.refreshToken())
        runBlocking { session.unlink(UnlinkMode.Relink) }

        assertEquals(listOf("refresh-1"), h.presented())
        assertEquals(0, h.arrivals("/api/devices/me/unlink").size)
        assertNull(h.store.refreshToken())
    }

    // 16. Cancelling and unlinking while a refresh is running.

    @Test
    fun `cancelling who asked for a refresh does not lose the rotated token`() {
        val session = h.linked()
        h.tokenAnswers += { h.tokens().setHeadersDelay(300, TimeUnit.MILLISECONDS) }
        expire()

        runBlocking {
            val asking = async(Dispatchers.IO) { session.refreshAccessToken("access-1") }
            h.await("sent") { h.presented().size == 1 }
            asking.cancelAndJoin()
        }

        h.await("saved") { h.store.refreshToken() == "refresh-2" }
        assertEquals("access-2", session.accessToken())
        assertEquals(listOf("refresh-1"), h.presented())
    }

    @Test
    fun `unlinking during a refresh waits for it and leaves nothing behind`() {
        val session = h.linked()
        h.tokenAnswers += { h.tokens().setHeadersDelay(300, TimeUnit.MILLISECONDS) }
        val pool = Executors.newSingleThreadExecutor()
        val refresh = pool.submit { runCatching { session.refreshAccessToken("access-1") } }
        h.await("sent") { h.presented().size == 1 }

        runBlocking { session.unlink(UnlinkMode.Revoke) }

        refresh.get(10, TimeUnit.SECONDS)
        pool.shutdown()
        assertNull(h.store.refreshToken())
        assertEquals("Bearer access-2", h.arrivals("/api/devices/me/unlink").single().request.getHeader("Authorization"))
        assertEquals(SessionState.None, h.state(session))
    }

    // 17. No network at all.

    @Test
    fun `without network the token is not spent`() {
        h.linked()
        Relay(h.server.url.substringAfterLast(':').trimEnd('/').toInt()).use { relay ->
            val session = h.session(primary = relay.url)
            relay.down()

            assertTrue(failure { session.refreshAccessToken("access-1") } is IOException)
            assertEquals(emptyList<String>(), h.presented())
            assertEquals("refresh-1", h.store.refreshToken())

            relay.up()
            assertEquals("access-2", session.refreshAccessToken("access-1"))
        }
    }
}
