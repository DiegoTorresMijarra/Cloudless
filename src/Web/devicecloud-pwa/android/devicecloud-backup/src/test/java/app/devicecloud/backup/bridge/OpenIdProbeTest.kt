package app.devicecloud.backup.bridge

import kotlinx.coroutines.runBlocking
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

@RunWith(RobolectricTestRunner::class)
class OpenIdProbeTest {
    private val server = MockWebServer()
    private val other = MockWebServer()

    @After
    fun stop() {
        server.shutdown()
        other.shutdown()
    }

    private fun responds(response: MockResponse): Boolean {
        server.enqueue(response)
        return runBlocking { OpenIdProbe(2_000).responds(server.url("/").toString().removeSuffix("/")) }
    }

    private val configuration = """{"issuer":"https://nas.local/"}"""

    @Test
    fun acceptsAnOpenIdConfiguration() {
        assertEquals(true, responds(MockResponse().setBody(configuration)))
        assertEquals("/.well-known/openid-configuration", server.takeRequest().path)
    }

    @Test
    fun rejectsOtherAnswers() = assertEquals(
        listOf(false, false, false),
        listOf(
            responds(MockResponse().setResponseCode(404).setBody(configuration)),
            responds(MockResponse().setBody("<html></html>")),
            responds(MockResponse().setBody("{}")),
        ),
    )

    @Test
    fun doesNotFollowARedirectToAnotherHost() {
        other.enqueue(MockResponse().setBody(configuration))

        val result = responds(
            MockResponse().setResponseCode(302)
                .setHeader("Location", other.url("/.well-known/openid-configuration")),
        )

        assertEquals(false to 0, result to other.requestCount)
    }

    @Test
    fun rejectsAServerThatIsNotThere() {
        val origin = server.url("/").toString().removeSuffix("/")
        server.shutdown()

        assertEquals(false, runBlocking { OpenIdProbe(2_000).responds(origin) })
    }
}
