package app.devicecloud.backup.bridge

import app.devicecloud.engine.platform.fakes.InMemoryEngineStateStore
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.sync.Mutex
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.StateTransaction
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
    private val confirmed = mutableListOf<List<ServerToConfirm>>()
    private var pending: CompletableDeferred<Boolean>? = null

    private val configurator = ShellConfigurator(
        store,
        { linked },
        { probed += it; it in answering },
        { servers -> confirmed += servers; shown += servers.map { it.authority }; pending?.await() ?: accept },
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

    @Test
    fun tellsTheUserWhichServersAnswered() {
        answering = setOf("https://nas.local:8443")
        configure("https://nas.local:8443", "https://nas.ts.net")
        answering = setOf("https://nas.ts.net")
        configure("https://nas.local:8443", "https://nas.ts.net")

        assertEquals(
            listOf(listOf(true, false), listOf(false, true)),
            confirmed.map { servers -> servers.map { it.responded } },
        )
    }

    @Test
    fun theOriginOfTheAppIsNotAServer() {
        answering = setOf("https://localhost", "https://nas.local:8443")

        assertEquals(
            listOf("invalid_server_url", "invalid_server_url"),
            listOf(configure("https://LOCALHOST:443/"), configure("https://nas.local:8443", "https://localhost")),
        )
        assertEquals(emptyList<List<String>>(), shown)
    }

    @Test
    fun checksTheLinkInTheTransactionThatSaves() {
        val transactions = mutableListOf<MutableList<String>>()
        val recording = object : EngineStateStore {
            override suspend fun <T> transaction(block: StateTransaction.() -> T): T = store.transaction {
                val keys = mutableListOf<String>().also { transactions += it }
                val inner = this
                object : StateTransaction by inner {
                    override fun config(key: String) = inner.config(key).also { keys += "read $key" }
                    override fun putConfig(key: String, value: String?) =
                        inner.putConfig(key, value).also { keys += "write $key" }
                }.block()
            }
        }

        runBlocking {
            ShellConfigurator(recording, { null }, { true }, { true }, false)
                .configure("https://nas.local:8443", null)
        }

        val saving = transactions.single { "write serverUrls" in it }
        assertEquals(true, "read deviceId" in saving)
    }

    /** `link` (0247) holds the same lock while it saves the Device. */
    @Test
    fun doesNotSaveWhileADeviceIsBeingLinked() = runBlocking {
        val lock = Mutex(locked = true)
        val locked = ShellConfigurator(store, { linked }, { true }, { true }, false, lock)

        val result = async(Dispatchers.Unconfined) {
            runCatching { locked.configure("https://nas.ts.net", null) }.exceptionOrNull()
        }
        val savedWhileLinking = stored()
        linked = listOf("https://nas.local:8443")
        lock.unlock()

        assertEquals(null, savedWhileLinking)
        assertEquals("server_change_requires_unlink", (result.await() as? BridgeError)?.code)
    }

    @Test
    fun readsTheStateOnceUntilTheServersAreConfiguredAgain() = runBlocking {
        var reads = 0
        val counting = object : EngineStateStore {
            override suspend fun <T> transaction(block: StateTransaction.() -> T): T {
                reads++
                return store.transaction(block)
            }
        }
        val cache = ServerUrlCache()
        fun configurator() = ShellConfigurator(counting, { null }, { true }, { true }, false, Mutex(), cache)
        configurator().configure("https://nas.local:8443", null)
        reads = 0

        val first = configurator().serverUrls()
        val second = configurator().serverUrls()
        val readsOfTwoCalls = reads
        configurator().configure("https://nas.ts.net", null)

        assertEquals(listOf("https://nas.local:8443") to listOf("https://nas.local:8443"), first to second)
        assertEquals(1, readsOfTwoCalls)
        assertEquals(listOf("https://nas.ts.net"), configurator().serverUrls())
    }
}
