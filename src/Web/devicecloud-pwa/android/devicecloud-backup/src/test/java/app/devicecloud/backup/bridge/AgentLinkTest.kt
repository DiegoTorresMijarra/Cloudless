package app.devicecloud.backup.bridge

import android.content.Context
import androidx.test.core.app.ApplicationProvider
import androidx.work.Configuration
import androidx.work.WorkManager
import androidx.work.testing.SynchronousExecutor
import androidx.work.testing.WorkManagerTestInitHelper
import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.StoredCredential
import app.devicecloud.engine.platform.fakes.InMemoryCredentialStore
import app.devicecloud.engine.session.SessionState
import app.devicecloud.engine.session.UnlinkMode
import java.io.IOException
import java.time.Duration
import java.time.Instant
import java.util.concurrent.CopyOnWriteArrayList
import kotlinx.coroutines.runBlocking
import okhttp3.mockwebserver.Dispatcher
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okhttp3.mockwebserver.RecordedRequest
import org.json.JSONArray
import org.json.JSONObject
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/** Unlinking and linking another account with the graph, the sessions and the SQLite state of the app. */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [36])
class AgentLinkTest {
    /** Fails to save the credential of one Device, for as long as [failFor] names it. */
    private class FailingVault(private val real: CredentialStore = InMemoryCredentialStore()) : CredentialStore {
        @Volatile var failFor: String? = null

        override suspend fun load() = real.load()

        override suspend fun save(credential: StoredCredential) {
            if (credential.deviceId == failFor) throw IOException("The credential could not be written")
            real.save(credential)
        }

        override suspend fun delete() = real.delete()
    }

    private val context: Context = ApplicationProvider.getApplicationContext()
    private val server = MockWebServer()
    private val vault = FailingVault()
    private val jobRequests = CopyOnWriteArrayList<String>()
    private lateinit var graph: AgentGraph

    @Before
    fun start() {
        WorkManagerTestInitHelper.initializeTestWorkManager(
            context,
            Configuration.Builder().setExecutor(SynchronousExecutor()).build(),
        )
        AgentGraph.replaceForTest(context, vault)
        graph = AgentGraph.of(context)
        server.dispatcher = object : Dispatcher() {
            override fun dispatch(request: RecordedRequest) = answer(request)
        }
        server.start()
        runBlocking {
            val url = server.url("/").toString()
            graph.store.transaction { putConfig("serverUrls", JSONArray(listOf(url)).toString()) }
            vault.save(StoredCredential("refresh-A", DEVICE_A, listOf(url), Instant.now(), confirmed = true))
        }
    }

    @After
    fun stop() {
        WorkManager.getInstance(context).cancelAllWork().result.get()
        AgentGraph.replaceForTest(null, null)
        server.shutdown()
    }

    private fun answer(request: RecordedRequest): MockResponse = when (request.path) {
        "/.well-known/openid-configuration" ->
            MockResponse().setBody(JSONObject().put("issuer", server.url("/").toString()).toString())
        // The code and the refresh token say whose they are.
        "/connect/token" -> tokens(if (request.body.readUtf8().contains(Regex("(link_code|refresh_token)=[^&]*B"))) "B" else "A")
        "/api/backup/device/jobs" -> {
            val account = request.getHeader("Authorization").orEmpty().substringAfterLast('-')
            jobRequests += account
            MockResponse().setBody(
                JSONObject().put("deviceId", "device-$account").put("serverTime", Instant.now().toString())
                    .put("jobs", JSONArray()).put("device", JSONObject.NULL).toString(),
            )
        }
        "/api/devices/me/unlink" -> MockResponse().setResponseCode(204)
        else -> MockResponse().setResponseCode(404)
    }

    private fun tokens(account: String) = MockResponse().setBody(
        JSONObject()
            .put("access_token", "access-$account").put("refresh_token", "next-$account")
            .put("expires_in", 3600).put("token_type", "Bearer").put("device_id", "device-$account")
            .put("dc_owner_user_name", account).put("dc_owner_display_name", account).toString(),
    )

    private fun linker() = graph.linker({ true }, "Phone")

    private suspend fun stored() = vault.load()?.let { it.deviceId to it.confirmed }

    @Test
    fun theBridgeKnowsThatATickCouldNotSaveTheCredential() = runBlocking {
        vault.failFor = DEVICE_A
        runCatching { graph.jobs.refresh() }

        assertEquals(SessionState.CredentialNotPersisted.wire(), graph.statusReport().read().getString("credentialState"))
    }

    @Test
    fun theRetryOfAnUnlinkedAccountNeverReplacesTheCredentialOfTheNextOne() = runBlocking {
        vault.failFor = DEVICE_A
        runCatching { graph.jobs.refresh() }
        linker().unlink(UnlinkMode.Local)
        linker().link("CODE-B", "Phone")
        assertEquals(DEVICE_B to true, stored())

        vault.failFor = null

        // A retry that survived comes at 1, 3 or 7 seconds: the wait is for something that must not happen.
        val deadline = System.nanoTime() + RETRY_WINDOW.toNanos()
        while (vault.load()?.deviceId == DEVICE_B && System.nanoTime() < deadline) Thread.yield()
        assertEquals(DEVICE_B to true, stored())
    }

    @Test
    fun theJobsOfTheNextAccountAreAskedWithItsOwnToken() = runBlocking {
        graph.jobs.refresh()
        linker().unlink(UnlinkMode.Local)
        jobRequests.clear()
        linker().link("CODE-B", "Phone")

        graph.jobs.refresh()

        assertFalse("Jobs were asked with the token of the unlinked account: $jobRequests", "A" in jobRequests)
        assertEquals(DEVICE_B, graph.store.transaction { config("scheduler.deviceId") })
    }

    private companion object {
        const val DEVICE_A = "device-A"
        const val DEVICE_B = "device-B"
        val RETRY_WINDOW: Duration = Duration.ofSeconds(8)
    }
}
