package app.devicecloud.backup.platform

import androidx.test.core.app.ApplicationProvider
import app.devicecloud.engine.http.AgentIdentity
import app.devicecloud.engine.http.ServerAddresses
import app.devicecloud.engine.platform.fakes.FakeEngineClock
import app.devicecloud.engine.session.DeviceSession
import app.devicecloud.engine.session.confirmLink
import java.io.File
import java.time.Instant
import kotlinx.coroutines.runBlocking
import okhttp3.mockwebserver.Dispatcher
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okhttp3.mockwebserver.RecordedRequest
import org.junit.After
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

private const val ACCESS = "at-5d2b81e4-never-on-disk"
private const val REFRESH = "rt-90cc17af-never-in-clear"

/** A session over the real stores: neither token may be readable in any file of the app. */
@RunWith(RobolectricTestRunner::class)
class DeviceSessionFilesTest {
    private val server = MockWebServer().apply {
        dispatcher = object : Dispatcher() {
            override fun dispatch(request: RecordedRequest) = MockResponse().setBody(
                if (request.path == "/connect/token") {
                    """{"access_token":"$ACCESS","refresh_token":"$REFRESH","expires_in":3600,
                        "token_type":"Bearer","device_id":"device-1"}"""
                } else {
                    """{"issuer":"fake"}"""
                },
            )
        }
        start()
    }

    @After
    fun stop() = server.shutdown()

    @Test
    fun noTokenOfALinkedSessionReachesTheFiles() {
        val context = ApplicationProvider.getApplicationContext<android.content.Context>()
        val app = context.dataDir
        val credentials = KeystoreCredentialStore(KeystoreCredentialStore.directoryOf(context), JvmCredentialKeys(), {})
        val state = SqliteEngineStateStore(File(context.noBackupFilesDir, "engine"), credentials) { Instant.EPOCH }
        val log = mutableListOf<String>()
        val session = DeviceSession(
            ServerAddresses(server.url("/").toString(), null, allowLoopbackHttp = true),
            AgentIdentity("1.0.0", "arm64-v8a"),
            credentials,
            state,
            FakeEngineClock(),
            { log += it },
        )

        runBlocking {
            session.link("CODE-1234", "Pixel 9")
            session.confirmLink()
        }
        assertTrue(session.accessToken() == ACCESS)
        state.close()

        val files = app.walkTopDown().filter { it.isFile }.toList() +
            context.noBackupFilesDir.walkTopDown().filter { it.isFile }
        val onDisk = (files.map { it.readBytes().toString(Charsets.ISO_8859_1) } + log).joinToString("")
        assertTrue("the search sees what is stored", "device-1" in onDisk)
        assertFalse(ACCESS in onDisk)
        assertFalse(REFRESH in onDisk)
    }
}
