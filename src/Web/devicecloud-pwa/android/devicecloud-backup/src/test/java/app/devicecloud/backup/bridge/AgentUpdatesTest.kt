package app.devicecloud.backup.bridge

import android.content.Context
import androidx.test.core.app.ApplicationProvider
import androidx.work.testing.TestListenableWorkerBuilder
import androidx.work.testing.WorkManagerTestInitHelper
import app.devicecloud.engine.platform.StoredCredential
import app.devicecloud.engine.platform.fakes.InMemoryCredentialStore
import java.time.Instant
import kotlinx.coroutines.runBlocking
import okhttp3.mockwebserver.Dispatcher
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okhttp3.mockwebserver.RecordedRequest
import org.json.JSONArray
import org.json.JSONObject
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf

/** The update of the graph against a server: the tick looks for it, with the channel and session of the Agent. */
@RunWith(RobolectricTestRunner::class)
class AgentUpdatesTest {
    private val context: Context = ApplicationProvider.getApplicationContext()
    private val server = MockWebServer()
    private val vault = InMemoryCredentialStore()
    private val requests = mutableListOf<Pair<String?, String?>>()
    private lateinit var graph: AgentGraph

    @Before
    fun start() {
        WorkManagerTestInitHelper.initializeTestWorkManager(context)
        // The test package has no version name, and the offer compares it.
        shadowOf(context.packageManager).getInternalMutablePackageInfo(context.packageName).versionName = "1.0.0"
        AgentGraph.replaceForTest(context, vault)
        graph = AgentGraph.of(context)
        server.dispatcher = object : Dispatcher() {
            override fun dispatch(request: RecordedRequest): MockResponse {
                synchronized(requests) { requests += request.path to request.getHeader("Authorization") }
                return answer(request.path)
            }
        }
        server.start()
    }

    @After
    fun stop() {
        AgentGraph.replaceForTest(null, null)
        server.shutdown()
    }

    private fun answer(path: String?): MockResponse = when (path) {
        "/.well-known/openid-configuration" ->
            MockResponse().setBody(JSONObject().put("issuer", server.url("/").toString()).toString())
        "/connect/token" -> MockResponse().setBody(
            JSONObject()
                .put("access_token", "access").put("refresh_token", "next")
                .put("expires_in", 3600).put("token_type", "Bearer").put("device_id", "device")
                .put("dc_owner_user_name", "lucia").put("dc_owner_display_name", "Lucia").toString(),
        )
        "/api/backup/device/jobs" -> MockResponse().setBody(
            JSONObject().put("deviceId", "device").put("serverTime", Instant.now().toString())
                .put("jobs", JSONArray()).put("device", JSONObject.NULL).toString(),
        )
        "/api/agent-releases" -> MockResponse().setBody(catalog().toString())
        else -> MockResponse().setResponseCode(404)
    }

    private fun catalog() = JSONObject()
        .put("version", "9.0.0").put("publishedAt", JSONObject.NULL).put("protocol", JSONObject.NULL)
        .put("signingPublicKey", JSONObject.NULL)
        .put(
            "packages",
            JSONArray().put(
                JSONObject()
                    .put("product", "devicecloud-android").put("os", "android").put("arch", "universal")
                    .put("kind", "apk").put("fileName", "devicecloud-9.0.0.apk").put("size", 4)
                    .put("sha256", "sha256:" + "0".repeat(64)).put("downloadUrl", "/d").put("signatureUrl", "/s")
                    .put("androidVersionCode", 90000).put("androidMinSdk", 29),
            ),
        )

    private fun link() = runBlocking {
        vault.save(StoredCredential("refresh", "device", listOf(server.url("/").toString()), Instant.now(), confirmed = true))
    }

    private fun tick() = runBlocking { TestListenableWorkerBuilder<TickWorker>(context).build().doWork() }

    private fun asked(path: String) = synchronized(requests) { requests.filter { it.first == path } }

    @Test
    fun theTickLooksForANewVersionWithTheSessionOfTheDevice() {
        link()

        tick()

        assertEquals(listOf("/api/agent-releases" to "Bearer access"), asked("/api/agent-releases"))
        assertEquals("9.0.0", runBlocking { graph.updates.status().available?.version })
    }

    @Test
    fun theDownloadGoesToTheConfiguredServerWithTheSessionOfTheDevice() {
        link()
        tick()

        runCatching { runBlocking { graph.updates.download() } }

        assertEquals(
            listOf("Bearer access"),
            asked("/api/agent-releases/packages/devicecloud-9.0.0.apk").map { it.second },
        )
    }

    @Test
    fun anUnlinkedDeviceAsksNothing() {
        tick()

        assertEquals(emptyList<Pair<String?, String?>>(), requests)
    }
}
