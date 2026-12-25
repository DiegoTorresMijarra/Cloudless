package app.devicecloud.engine.session

import app.devicecloud.engine.protocol.v1.ProtocolException
import java.net.ServerSocket
import kotlinx.coroutines.runBlocking
import okhttp3.mockwebserver.SocketPolicy
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class DeviceSessionLinkTest {
    @get:Rule
    val h = SessionHarness()

    private fun failure(block: suspend () -> Unit): Throwable? = runCatching { runBlocking { block() } }.exceptionOrNull()

    private fun thrown(block: suspend () -> Unit): String = failure(block)?.stackTraceToString() ?: throw AssertionError("expected a failure")

    private fun config(key: String) = runBlocking { h.db.transaction { config(key) } }

    @Test
    fun `link saves the credential before returning and waits for the confirmation`() {
        val session = h.session()
        val account = runBlocking { session.link("CODE-1234", "Pixel de Lucía") }

        assertEquals("refresh-1", h.store.refreshToken())
        assertEquals(LinkedAccount("device-1", "lucia", "Lucía"), account)
        assertEquals(SessionStatus(SessionState.LinkPendingConfirmation, account), runBlocking { session.status() })
        val sent = h.arrivals("/connect/token").single()
        val form = sent.request.form(sent.body)
        assertEquals("urn:devicecloud:params:oauth:grant-type:device_link_code", form["grant_type"])
        assertEquals("devicecloud-agent", form["client_id"])
        assertEquals("CODE-1234", form["link_code"])
        assertEquals("Pixel de Lucía", form["device_name"])
        assertEquals("android", form["platform"])
        assertEquals("offline_access dc.api", form["scope"])
        assertTrue("no token while pending", runCatching { session.accessToken() }.exceptionOrNull() is NotLinked)
    }

    @Test
    fun `the pending confirmation survives the death of the process until it is confirmed`() {
        runBlocking { h.session().link("CODE-1234", "phone") }

        val restarted = h.session()
        assertEquals(
            SessionStatus(SessionState.LinkPendingConfirmation, LinkedAccount("device-1", "lucia", "Lucía")),
            runBlocking { restarted.status() },
        )
        runBlocking { restarted.confirmLink() }
        assertEquals(SessionState.Active, h.state(restarted))
        assertEquals(SessionState.Active, h.state(h.session()))
        assertEquals("access-2", h.session().accessToken())
    }

    @Test
    fun `rejecting the link revokes it and deletes the credential`() {
        val session = h.session()
        runBlocking { session.link("CODE-1234", "phone") }

        assertTrue(runBlocking { session.rejectLink() })

        val unlink = h.arrivals("/api/devices/me/unlink").single()
        assertTrue(unlink.body.replace(" ", "").contains("\"revoke\":true"))
        assertEquals("Bearer access-1", unlink.request.getHeader("Authorization"))
        assertNull(h.store.refreshToken())
        assertEquals(SessionState.None, h.state(session))
        assertEquals(SessionState.None, h.state(h.session()))
    }

    @Test
    fun `rejecting without network does not leave the credential in the phone`() {
        val session = h.session()
        runBlocking { session.link("CODE-1234", "phone") }
        h.unlinkAnswers += { h.status(503) }

        assertFalse(runBlocking { session.rejectLink() })

        assertNull(h.store.refreshToken())
        assertEquals(SessionState.None, h.state(session))
    }

    /** A Device that was linked and confirmed, and whose refresh token the server no longer takes. */
    private fun relinkRequired(): DeviceSession {
        val first = h.session()
        runBlocking {
            first.link("CODE-1", "phone")
            first.confirmLink()
        }
        val session = h.session()
        h.tokenAnswers += { h.oauthError("invalid_grant") }
        assertTrue(runCatching { session.accessToken() }.exceptionOrNull() is RelinkRequired)
        return session
    }

    @Test
    fun `rejecting a relink does not revoke the Device, which keeps waiting to be relinked`() {
        val session = relinkRequired()
        val account = runBlocking { session.link("CODE-2", "phone") }

        assertFalse("not revoked", runBlocking { session.rejectLink() })

        val unlink = h.arrivals("/api/devices/me/unlink").single()
        assertTrue(unlink.body.replace(" ", "").contains("\"revoke\":false"))
        assertNull(h.store.refreshToken())
        assertEquals(SessionStatus(SessionState.RelinkRequired, account), runBlocking { session.status() })
        assertEquals(SessionStatus(SessionState.RelinkRequired, account), runBlocking { h.session().status() })
        // And it can be relinked again, with what was backed up still known as its own.
        runBlocking {
            session.link("CODE-3", "phone")
            session.confirmLink()
        }
        assertEquals(SessionState.Active, h.state(session))
    }

    @Test
    fun `a relink rejected without network is not left with a credential either`() {
        val session = relinkRequired()
        runBlocking { session.link("CODE-2", "phone") }
        h.unlinkAnswers += { h.status(503) }

        assertFalse(runBlocking { session.rejectLink() })

        assertNull(h.store.refreshToken())
        assertEquals(SessionState.RelinkRequired, h.state(h.session()))
    }

    @Test
    fun `a relink rejected after the death of the process is still a relink`() {
        val session = relinkRequired()
        runBlocking { session.link("CODE-2", "phone") }

        val restarted = h.session()
        assertFalse(runBlocking { restarted.rejectLink() })

        assertTrue(h.arrivals("/api/devices/me/unlink").single().body.replace(" ", "").contains("\"revoke\":false"))
        assertEquals(SessionState.RelinkRequired, h.state(restarted))
    }

    @Test
    fun `rejecting the link of the Device the page asked to relink leaves it waiting, even after the death of the process`() {
        // A reinstalled app: the phone knows nothing of the Device, the page does.
        val account = runBlocking { h.session().link("CODE-1", "phone", "device-1") }

        val restarted = h.session()
        assertTrue("known", runBlocking { restarted.linkIsOfKnownDevice() })
        assertFalse("not revoked", runBlocking { restarted.rejectLink() })

        assertTrue(h.arrivals("/api/devices/me/unlink").single().body.replace(" ", "").contains("\"revoke\":false"))
        assertNull(h.store.refreshToken())
        assertEquals(SessionStatus(SessionState.RelinkRequired, account), runBlocking { h.session().status() })
        runBlocking {
            restarted.link("CODE-2", "phone", "device-1")
            restarted.confirmLink()
        }
        assertEquals(SessionState.Active, h.state(h.session()))
    }

    @Test
    fun `the Device the page asked to relink is known even when the state of the new link could not be written`() {
        h.store.afterSave = { h.diskFull = true }
        runBlocking { h.session().link("CODE-1", "phone", "device-1") }
        h.store.afterSave = {}
        h.diskFull = false

        val restarted = h.session()
        assertFalse("not revoked", runBlocking { restarted.rejectLink() })

        assertEquals(SessionState.RelinkRequired, h.state(h.session()))
        assertEquals("device-1", runBlocking { h.session().status() }.account?.deviceId)
    }

    @Test
    fun `another Device than the one the page asked to relink is new and is revoked`() {
        val session = h.session()
        runBlocking { session.link("CODE-1", "phone", "device-2") }

        assertFalse(runBlocking { session.linkIsOfKnownDevice() })
        assertTrue(runBlocking { session.rejectLink() })
        assertEquals(SessionState.None, h.state(h.session()))
    }

    @Test
    fun `the Device asked to relink is forgotten with the link it was asked for`() {
        val session = h.session()
        h.tokenAnswers += { h.oauthError("invalid_grant") }
        failure { session.link("OLD-CODE", "phone", "device-1") }

        runBlocking { session.link("CODE-2", "phone") }

        assertFalse(runBlocking { session.linkIsOfKnownDevice() })
    }

    @Test
    fun `an expired code gives invalid_grant and saves nothing`() {
        val session = h.session()
        h.tokenAnswers += { h.oauthError("invalid_grant") }

        val error = failure { session.link("OLD-CODE", "phone") }

        assertEquals("invalid_grant", (error as? ProtocolException)?.code)
        assertEquals(0, h.store.saves)
        assertEquals(SessionState.None, h.state(session))
        assertEquals(SessionState.None, h.state(h.session()))
    }

    @Test
    fun `a lost answer to the exchange is an unknown outcome and the code is not sent again`() {
        for (lost in listOf({ h.tooLate() }, { h.status(502) }, { h.ok("<html>portal</html>") })) {
            val session = h.session()
            val before = h.arrivals("/connect/token").size
            h.tokenAnswers += lost

            val error = failure { session.link("CODE-1234", "phone") }

            assertTrue("$error", error is LinkOutcomeUnknown)
            assertEquals(before + 1, h.arrivals("/connect/token").size)
            assertEquals(SessionState.LinkOutcomeUnknown, h.state(session))
            assertEquals(SessionState.LinkOutcomeUnknown, h.state(h.session()))
            assertNull(h.store.refreshToken())
        }
    }

    @Test
    fun `a process that dies during the exchange comes back with an unknown outcome`() {
        var written: String? = null
        h.tokenAnswers += {
            written = config("session.phase")
            h.tokens()
        }
        runBlocking { h.session().link("CODE-1234", "phone") }

        // What a process that died there would find: the phase and no credential.
        runBlocking {
            h.store.delete()
            h.db.transaction { putConfig("session.phase", written) }
        }

        assertEquals(SessionState.LinkOutcomeUnknown, h.state(h.session()))
    }

    @Test
    fun `an exchange that never left is a network failure and nothing is unknown`() {
        val dead = ServerSocket(0).use { "http://127.0.0.1:${it.localPort}/" }
        val session = h.session(dead)

        val error = failure { session.link("CODE-1234", "phone") }

        assertTrue("$error", error is java.io.IOException && error !is LinkOutcomeUnknown)
        assertEquals(SessionState.None, h.state(session))
    }

    @Test
    fun `a code exchanged but not saved leaves the Device unlinked and sends nothing else`() {
        val session = h.session()
        h.store.failingSaves = 1

        val error = failure { session.link("CODE-1234", "phone") }

        assertTrue("$error", error is CredentialNotPersisted)
        assertEquals(1, h.requests())
        assertNull(h.store.refreshToken())
        assertEquals(SessionState.CredentialNotPersisted, h.state(session))
        assertEquals(SessionState.None, h.state(h.session()))
    }

    @Test
    fun `linking again to another Device drops the index when confirmed and the same Device keeps it`() {
        val session = h.linked()
        h.indexOne()
        for ((id, expected) in listOf("device-1" to 1, "device-2" to 0)) {
            h.tokenAnswers += { h.oauthError("invalid_grant") }
            session.refreshAccessToken(session.accessToken())
            assertEquals(SessionState.RelinkRequired, h.state(session))
            h.deviceId = id

            runBlocking { session.link("CODE-AGAIN", "phone") }
            runBlocking { session.confirmLink() }

            assertEquals(expected, h.indexed())
        }
    }

    @Test
    fun `only the Device whose account was shown is confirmed`() {
        val session = h.session()
        runBlocking { session.link("CODE-1234", "phone") }

        val failed = runCatching { runBlocking { session.confirmLink("device-2") } }.exceptionOrNull()

        assertTrue("confirming another Device went through", failed is IllegalStateException)
        assertEquals(false, h.confirmed())
    }

    @Test
    fun `the confirmation is saved in the credential`() {
        val session = h.session()
        runBlocking { session.link("CODE-1234", "phone") }
        assertEquals(false, h.confirmed())

        runBlocking { session.confirmLink() }

        assertEquals(true, h.confirmed())
    }

    @Test
    fun `a confirmation that cannot be saved leaves the link pending`() {
        val session = h.session()
        runBlocking { session.link("CODE-1234", "phone") }
        h.store.failingSaves = 1

        assertTrue(failure { session.confirmLink() } is CredentialNotPersisted)

        assertEquals(SessionState.LinkPendingConfirmation, h.state(session))
        runBlocking { session.confirmLink() }
        assertEquals(SessionState.Active, h.state(session))
    }

    @Test
    fun `a rebuilt state neither asks to confirm again nor activates a link that was not confirmed`() {
        runBlocking { h.session().link("CODE-1234", "phone") }
        h.rebuildState()

        val pending = h.session()
        assertEquals(
            SessionStatus(SessionState.LinkPendingConfirmation, LinkedAccount("device-1", null, null)),
            runBlocking { pending.status() },
        )
        assertTrue(failure { pending.accessToken() } is NotLinked)
        runBlocking { pending.confirmLink() }
        h.rebuildState()

        assertEquals(SessionState.Active, h.state(h.session()))
        assertEquals("access-2", h.session().accessToken())
    }

    @Test
    fun `losing what only the state holds does no harm`() {
        val session = h.linked()
        h.tokenAnswers += { h.oauthError("invalid_grant") }
        session.refreshAccessToken(session.accessToken())
        h.rebuildState()

        // The server says it again.
        val restarted = h.session()
        h.tokenAnswers += { h.oauthError("invalid_grant") }
        assertTrue(failure { restarted.accessToken() } is RelinkRequired)
        assertEquals(SessionState.RelinkRequired, h.state(restarted))

        h.tokenAnswers += { h.status(502) }
        assertTrue(failure { restarted.link("LOST-CODE", "phone") } is LinkOutcomeUnknown)
        assertEquals(SessionState.LinkOutcomeUnknown, h.state(h.session()))
        h.rebuildState()

        // The old credential is still there: it is tried again, and the server decides again.
        val again = h.session()
        assertEquals(SessionState.Active, h.state(again))
        runBlocking { again.unlink(UnlinkMode.Local) }
        runBlocking { again.link("CODE-AGAIN", "phone") }
        assertEquals(SessionState.LinkPendingConfirmation, h.state(again))
    }

    @Test
    fun `neither the code nor the tokens reach logs, exceptions or descriptions`() {
        val session = h.session()
        val texts = mutableListOf<String>()
        h.tokenAnswers += { h.oauthError("invalid_grant") }
        texts += thrown { session.link("SECRET-CODE", "phone") }
        h.tokenAnswers += { h.ok("""{"access_token":"SECRET-ACCESS"} trailing""") }
        texts += thrown { session.link("SECRET-CODE", "phone") }
        val account = runBlocking { session.link("SECRET-CODE", "phone") }
        texts += listOf(account.toString(), runBlocking { session.status() }.toString(), session.toString())
        texts += h.log

        for (secret in listOf("SECRET-CODE", "SECRET-ACCESS", "access-1", "refresh-1")) {
            assertEquals(secret, emptyList<String>(), texts.filter { secret in it })
        }
        assertFalse("the exchange was logged", h.log.isEmpty())
    }
}
