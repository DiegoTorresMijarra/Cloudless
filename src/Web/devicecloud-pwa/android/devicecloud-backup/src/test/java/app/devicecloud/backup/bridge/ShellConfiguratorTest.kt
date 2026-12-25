package app.devicecloud.backup.bridge

import app.devicecloud.engine.platform.fakes.InMemoryEngineStateStore
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

@RunWith(RobolectricTestRunner::class)
class ShellConfiguratorTest {
    private val store = InMemoryEngineStateStore()
    private var linked: List<String>? = null
    private var answering = setOf("https://nas.local:8443", "https://nas.ts.net")
    private var accept = true
    private val probed = mutableListOf<String>()
    private val shown = mutableListOf<List<String>>()
    private var pending: CompletableDeferred<Boolean>? = null

    private val configurator = ShellConfigurator(
        store,
        { linked },
        { probed += it; it in answering },
        { hosts -> shown += hosts; pending?.await() ?: accept },
        allowLoopbackHttp = false,
    )

    private fun configure(url: String?, altUrl: String? = null): String? = runBlocking {
        try {
            configurator.configure(url, altUrl)
            null
        } catch (error: BridgeError) {
            error.code
        }
    }

    private fun stored() = runBlocking { store.transaction { config("serverUrls") } }
    private fun urls() = runBlocking { configurator.serverUrls() }

    @Test
    fun savesBothUrlsPrimaryFirstAfterTheUserConfirmsTheHosts() {
        assertEquals(null, configure("https://NAS.local:8443/", "https://nas.ts.net"))

        assertEquals(listOf(listOf("nas.local:8443", "nas.ts.net")), shown)
        assertEquals("[\"https:\\/\\/nas.local:8443\",\"https:\\/\\/nas.ts.net\"]", stored())
        assertEquals(listOf("https://nas.local:8443", "https://nas.ts.net"), urls())
    }

    @Test
    fun ignoresAnAbsentOrRepeatedAlternative() {
        configure("https://nas.local:8443", "")
        assertEquals(listOf("https://nas.local:8443"), urls())

        configure("https://nas.local:8443", "https://nas.local:8443/")
        assertEquals(listOf("https://nas.local:8443"), urls())
    }

    @Test
    fun rejectsAnInvalidUrlBeforeTouchingTheNetwork() {
        val codes = listOf(
            configure(null),
            configure("http://nas.local"),
            configure("https://nas.local:8443", "https://user@nas.ts.net"),
        )

        assertEquals(List(3) { "invalid_server_url" }, codes)
        assertEquals(emptyList<String>() to emptyList<List<String>>(), probed to shown)
    }

    @Test
    fun rejectsAServerThatDoesNotAnswer() {
        assertEquals("server_not_reachable", configure("https://other.example"))
        assertEquals(emptyList<List<String>>() to null, shown to stored())
    }

    @Test
    fun acceptsWhenOnlyTheAlternativeAnswersFromThisNetwork() {
        answering = setOf("https://nas.ts.net")

        assertEquals(null, configure("https://nas.local:8443", "https://nas.ts.net"))
    }

    @Test
    fun savesNothingWhenTheUserCancels() {
        accept = false

        assertEquals("cancelled_by_user", configure("https://nas.local:8443"))
        assertEquals(null, stored())
    }

    @Test
    fun aSecondCallDoesNotStackADialog() = runBlocking {
        pending = CompletableDeferred()
        val first = async(Dispatchers.Unconfined) { configurator.configure("https://nas.local:8443", null) }

        val second = configure("https://nas.ts.net")
        pending!!.complete(true)
        first.await()

        assertEquals("cancelled_by_user", second)
        assertEquals(1, shown.size)
    }

    @Test
    fun aLaterCallWorksAfterACancelledOne() {
        accept = false
        configure("https://nas.local:8443")
        accept = true

        assertEquals(null, configure("https://nas.local:8443"))
        assertEquals(listOf("https://nas.local:8443"), urls())
    }

    @Test
    fun aLinkedDeviceMustBeUnlinkedBeforeChangingServer() {
        configure("https://nas.local:8443")
        linked = listOf("https://nas.local:8443")

        assertEquals("server_change_requires_unlink", configure("https://nas.ts.net"))
        assertEquals("server_change_requires_unlink", configure("https://nas.local:8443", "https://nas.ts.net"))
        assertEquals(listOf("https://nas.local:8443"), urls())
        assertEquals(1, shown.size)
    }

    @Test
    fun aDeviceIdInTheStateAlsoCountsAsLinked() {
        configure("https://nas.local:8443")
        runBlocking { store.transaction { putConfig("deviceId", "0190d4c0-0000-7000-8000-000000000000") } }

        assertEquals("server_change_requires_unlink", configure("https://nas.ts.net"))
    }

    @Test
    fun recoversTheServersFromTheLinkedDeviceWhenTheStateWasLost() {
        linked = listOf("https://nas.local:8443")

        assertEquals(listOf("https://nas.local:8443"), urls())
    }
}
