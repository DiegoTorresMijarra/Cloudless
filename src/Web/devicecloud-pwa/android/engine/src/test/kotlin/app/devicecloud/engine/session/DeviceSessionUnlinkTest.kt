package app.devicecloud.engine.session

import app.devicecloud.engine.platform.JobCopy
import java.time.Instant
import kotlin.time.Duration.Companion.minutes
import kotlin.time.toJavaDuration
import kotlinx.coroutines.runBlocking
import okhttp3.mockwebserver.SocketPolicy
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class DeviceSessionUnlinkTest {
    @get:Rule
    val h = SessionHarness()

    private fun unlink(session: DeviceSession, mode: UnlinkMode): Throwable? =
        runCatching { runBlocking { session.unlink(mode) } }.exceptionOrNull()

    private fun sent() = h.arrivals("/api/devices/me/unlink").map { it.body.replace(" ", "") }

    private fun assertGone(session: DeviceSession) {
        assertNull(h.store.refreshToken())
        assertEquals(SessionState.None, h.state(session))
        assertEquals(0, h.indexed())
    }

    private fun linked() = h.linked().also { h.indexOne() }

    @Test
    fun `each mode tells the server what it has to and forgets the link`() {
        for ((mode, expected) in listOf(
            UnlinkMode.Relink to listOf("{\"revoke\":false}"),
            UnlinkMode.Revoke to listOf("{\"revoke\":true}"),
            UnlinkMode.Local to emptyList(),
        )) {
            val session = linked()
            val before = sent().size

            assertNull(unlink(session, mode))

            assertEquals(expected, sent().drop(before))
            assertGone(session)
        }
    }

    @Test
    fun `repeating after a lost answer succeeds with 401 or device_not_active`() {
        val outcomes = listOf(
            "401" to { h.unlinkAnswers.addAll(List(2) { { h.status(401) } }) },
            "409" to { h.unlinkAnswers += { h.status(409, """{"code":"device_not_active"}""") } },
            "invalid_grant" to {
                h.unlinkAnswers += { h.status(401) }
                h.tokenAnswers += { h.oauthError("invalid_grant") }
            },
        )
        for ((name, second) in outcomes) {
            val session = linked()
            h.unlinkAnswers += { h.status(204).setSocketPolicy(SocketPolicy.DISCONNECT_AFTER_REQUEST) }
            assertNotNull("$name: the lost answer fails", unlink(session, UnlinkMode.Relink))
            assertNotNull(h.store.refreshToken())
            second()

            assertNull(name, unlink(session, UnlinkMode.Relink))

            assertGone(session)
        }
    }

    @Test
    fun `an expired token is renewed and the unlink sent again`() {
        val session = linked()
        h.unlinkAnswers += { h.status(401) }

        assertNull(unlink(session, UnlinkMode.Revoke))

        assertEquals(2, sent().size)
        assertGone(session)
    }

    @Test
    fun `a failure of the server or the network keeps the link`() {
        val session = linked()
        for (answer in listOf({ h.status(500) }, { h.status(403, """{"code":"device_session_required"}""") })) {
            h.unlinkAnswers += answer

            assertNotNull(unlink(session, UnlinkMode.Revoke))

            assertEquals("refresh-1", h.store.refreshToken())
            assertEquals(SessionState.Active, h.state(session))
        }
        h.clock.advance(41.minutes.toJavaDuration())
        h.probeAnswers += { h.status(503) }
        h.probeAnswers.addAll(List(9) { { h.status(503) } })
        assertNotNull(unlink(session, UnlinkMode.Revoke))
        assertEquals("refresh-1", h.store.refreshToken())
    }

    @Test
    fun `unlinking locally stops the retries to save and nothing comes back`() {
        val session = linked()
        h.clock.advance(41.minutes.toJavaDuration())
        h.store.failingSaves = 1
        runCatching { session.accessToken() }
        h.await("a pause") { h.pauses.size == 1 }

        assertNull(unlink(session, UnlinkMode.Local))
        h.release()

        assertGone(session)
        assertTrue(runCatching { session.accessToken() }.exceptionOrNull() is NotLinked)
        assertNull(h.store.refreshToken())
    }

    @Test
    fun `nothing the scheduler waited for or counted survives the unlink`() {
        val keys = listOf(
            "scheduler.jobsEtag", "scheduler.uploadBandwidthLimit", "scheduler.deviceId",
            "scheduler.queryHold", "scheduler.runHold", "scheduler.registeredAt:job", "scheduler.clockAnchor:job",
        )
        val session = linked()
        runBlocking {
            h.db.transaction {
                replaceJobs(listOf(JobCopy("job", 1, true, "{}", Instant.parse("2026-03-04T05:06:07Z"))))
                keys.forEach { putConfig(it, "account A") }
            }
        }

        assertNull(unlink(session, UnlinkMode.Local))

        assertEquals(emptyList<String>(), runBlocking { h.db.transaction { keys.filter { config(it) != null } } })
    }

    @Test
    fun `a revoke with a credential nobody knew was dead fails instead of passing for done`() {
        val session = linked()
        h.unlinkAnswers += { h.status(401) }
        h.tokenAnswers += { h.oauthError("invalid_grant") }

        assertTrue(unlink(session, UnlinkMode.Revoke) is RelinkRequired)

        assertEquals(SessionState.RelinkRequired, h.state(session))
        assertEquals(1, h.indexed())
    }

    @Test
    fun `a rejected link whose credential is already dead is not said to be revoked`() {
        val session = h.session()
        runBlocking { session.link("CODE-1234", "Pixel") }
        h.unlinkAnswers += { h.status(401) }
        h.tokenAnswers += { h.oauthError("invalid_grant") }

        assertFalse(runBlocking { session.rejectLink() })

        assertNull(h.store.refreshToken())
    }
}
