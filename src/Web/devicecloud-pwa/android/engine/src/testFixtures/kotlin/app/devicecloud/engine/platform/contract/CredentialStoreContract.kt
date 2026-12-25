package app.devicecloud.engine.platform.contract

import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.CredentialUnreadable
import app.devicecloud.engine.platform.StoredCredential
import java.time.Instant
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test

enum class CredentialCapability { FailSave, MakeUnreadable }

abstract class CredentialStoreHarness {
    /** A new store over the same storage, as after a restart of the process. */
    abstract fun newStore(): CredentialStore

    open val unsupported: Map<CredentialCapability, String> get() = emptyMap()

    /** The next `save` fails in the middle. */
    open fun failNextSave(): Unit = notDeclared()

    /** The stored data can no longer be decrypted. */
    open fun makeUnreadable(): Unit = notDeclared()

    private fun notDeclared(): Nothing = error("Declare the capability in `unsupported` or implement it")
}

abstract class CredentialStoreContract {
    protected abstract fun newHarness(): CredentialStoreHarness

    private lateinit var harness: CredentialStoreHarness

    private val first = StoredCredential(
        refreshToken = "rt-first-secret-0123456789",
        deviceId = "8a1f0c1e-1111-4c1a-9a55-000000000001",
        serverUrls = listOf("https://nas.local:8443", "https://cloud.example.org"),
        issuedAt = Instant.parse("2026-05-01T10:11:12.345Z"),
    )
    private val second = first.copy(refreshToken = "rt-second-secret-9876543210", serverUrls = listOf("https://other"))

    @Before
    fun createHarness() {
        harness = newHarness()
    }

    private fun need(capability: CredentialCapability) = requireSimulable(harness.unsupported, capability)

    private fun load() = runBlocking { harness.newStore().load() }

    private fun save(credential: StoredCredential) = runBlocking { harness.newStore().save(credential) }

    private fun delete() = runBlocking { harness.newStore().delete() }

    @Test
    fun everySkippedCapabilityHasAReason() {
        harness.unsupported.forEach { (capability, reason) ->
            assertTrue("$capability without reason", reason.isNotBlank())
        }
    }

    @Test
    fun emptyStoreLoadsNull() {
        assertNull(load())
    }

    @Test
    fun savedCredentialIsLoadedAfterARestart() {
        save(first)

        assertEquals(first, load())
    }

    @Test
    fun theConfirmationOfTheLinkIsSavedWithTheCredential() {
        save(first)
        assertEquals(false, load()?.confirmed)
        save(first.copy(confirmed = true))

        assertEquals(true, load()?.confirmed)
    }

    @Test
    fun saveReplacesThePreviousCredential() {
        save(first)
        save(second)

        assertEquals(second, load())
    }

    @Test
    fun deleteRemovesTheCredentialAndCanBeRepeated() {
        save(first)
        delete()
        delete()

        assertNull(load())
    }

    @Test
    fun failedSaveThrowsAndKeepsThePreviousCredential() {
        need(CredentialCapability.FailSave)
        save(first)
        harness.failNextSave()

        val failure = runCatching { save(second) }.exceptionOrNull()

        assertTrue("save must throw", failure != null)
        assertFalse(failure!!.stackTraceToString().contains(second.refreshToken))
        assertEquals(first, load())
    }

    @Test
    fun unreadableCredentialThrowsAndIsNotDeleted() {
        need(CredentialCapability.MakeUnreadable)
        save(first)
        harness.makeUnreadable()

        repeat(2) {
            val failure = runCatching { load() }.exceptionOrNull()
            assertTrue("expected CredentialUnreadable but was $failure", failure is CredentialUnreadable)
            assertFalse(failure!!.stackTraceToString().contains(first.refreshToken))
        }
    }

    @Test
    fun unreadableCredentialCanBeReplacedOrDeleted() {
        need(CredentialCapability.MakeUnreadable)
        save(first)
        harness.makeUnreadable()
        delete()
        assertNull(load())
        save(second)

        assertEquals(second, load())
    }

    @Test
    fun textFormOfTheCredentialHidesTheToken() {
        save(first)

        assertFalse(load().toString().contains(first.refreshToken))
    }
}
