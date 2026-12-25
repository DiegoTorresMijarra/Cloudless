package app.devicecloud.backup.platform

import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.StoredCredential
import java.time.Instant
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

/** The injection point of issue 0255: dies only on a rotation, only once and only when asked to. */
class DieBeforeSavingRefreshTest {
    @get:Rule val folder = TemporaryFolder()

    private class Died : Error()

    private class Kept(var stored: StoredCredential?) : CredentialStore {
        override suspend fun load() = stored
        override suspend fun save(credential: StoredCredential) {
            stored = credential
        }
        override suspend fun delete() {
            stored = null
        }
    }

    private val first = StoredCredential("refresh-1", "device", listOf("https://server"), Instant.EPOCH, confirmed = true)
    private val kept = Kept(first)
    private val marker by lazy { folder.root.resolve(DieBeforeSavingRefresh.MARKER) }
    private val store by lazy { DieBeforeSavingRefresh(kept, marker) { throw Died() } }

    private fun save(credential: StoredCredential): Boolean = try {
        runBlocking { store.save(credential) }
        false
    } catch (_: Died) {
        true
    }

    @Test
    fun diesWithTheRotatedTokenUnsavedAndOnlyOnce() {
        marker.createNewFile()

        assertTrue("dies on the rotation", save(first.copy(refreshToken = "refresh-2")))
        assertEquals("the previous token is kept", "refresh-1", kept.stored?.refreshToken)
        assertFalse("the marker is spent", marker.exists())
        assertFalse(save(first.copy(refreshToken = "refresh-3")))
        assertEquals("refresh-3", kept.stored?.refreshToken)
    }

    @Test
    fun savesWithoutTheMarker() {
        assertFalse(save(first.copy(refreshToken = "refresh-2")))
        assertEquals("refresh-2", kept.stored?.refreshToken)
    }

    @Test
    fun letsThroughWhatIsNotARotation() {
        marker.createNewFile()

        assertFalse("the same token", save(first.copy(confirmed = false)))
        kept.stored = null
        assertFalse("a first link", save(first))
        assertFalse("another Device", save(first.copy(deviceId = "other", refreshToken = "refresh-2")))
        assertTrue(marker.exists())
    }
}
