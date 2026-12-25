package app.devicecloud.backup.bridge

import com.getcapacitor.JSObject
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.StateTransaction
import java.util.concurrent.atomic.AtomicBoolean
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import org.json.JSONArray

/** A rejection of the bridge, with a code of app-android.md §9. */
class BridgeError(val code: String?, val data: JSObject? = null) : Exception(code)

fun interface ServerProbe {
    suspend fun responds(serverOrigin: String): Boolean
}

/** A server the user is asked about; [responded] tells whether it answered from this network. */
data class ServerToConfirm(val authority: String, val responded: Boolean)

fun interface ServerConfirmation {
    /** [servers] has the primary one first. */
    suspend fun confirm(servers: List<ServerToConfirm>): Boolean
}

/** The configured server URLs, kept in memory because the CSP needs them on every request of the app. */
class ServerUrlCache {
    private var urls: List<String>? = null
    private var generation = 0

    @Synchronized
    fun get(): List<String>? = urls

    @Synchronized
    fun generation(): Int = generation

    /** Ignored if the cache was invalidated since [readAt], or if there is nothing to keep. */
    @Synchronized
    fun put(value: List<String>, readAt: Int) {
        if (readAt == generation && value.isNotEmpty()) urls = value
    }

    @Synchronized
    fun invalidate() {
        urls = null
        generation++
    }
}

/**
 * The server URLs of the app (app-android.md §3.4), kept in `AgentConfig`, the primary one first.
 *
 * [linkedServers] returns the servers of the linked Device, or null when the app is not linked.
 */
class ShellConfigurator(
    private val store: EngineStateStore,
    private val linkedServers: suspend () -> List<String>?,
    private val probe: ServerProbe,
    private val confirmation: ServerConfirmation,
    private val allowLoopbackHttp: Boolean,
    private val linkLock: Mutex = Mutex(),
    private val cache: ServerUrlCache = ServerUrlCache(),
    /** One dialog at a time, shared with the ones of `link` and `unlink`. */
    private val asking: AtomicBoolean = AtomicBoolean(),
) {
    suspend fun serverUrls(): List<String> {
        cache.get()?.let { return it }
        val readAt = cache.generation()
        // The state can be rebuilt empty; the credential keeps the servers of the linked Device.
        val urls = store.transaction { storedServerUrls() } ?: linkedServers().orEmpty()
        cache.put(urls, readAt)
        return urls
    }

    /** Throws [BridgeError]. A call made while another one runs is rejected, so dialogs never stack. */
    suspend fun configure(url: String?, alternativeUrl: String?) {
        if (!asking.compareAndSet(false, true)) throw BridgeError("cancelled_by_user")
        try {
            val servers = listOfNotNull(url.orEmpty(), alternativeUrl?.ifEmpty { null })
                .map { ServerUrl.parse(it, allowLoopbackHttp) ?: throw BridgeError("invalid_server_url") }
                .distinct()
            val origins = servers.map { it.origin }
            // The origin of the app is served by the app itself, never by a server.
            if (origins.any(NavigationPolicy::isAppUrl)) throw BridgeError("invalid_server_url")
            whenTheLinkAllows(origins) {}
            val responded = coroutineScope { origins.map { async { probe.responds(it) } }.awaitAll() }
            // The alternative may only be reachable from another network, and the other way round.
            if (responded.none { it }) throw BridgeError("server_not_reachable")
            val asked = servers.zip(responded) { server, answered -> ServerToConfirm(server.authority, answered) }
            if (!confirmation.confirm(asked)) throw BridgeError("cancelled_by_user")
            linkLock.withLock {
                whenTheLinkAllows(origins) { putConfig(SERVER_URLS, JSONArray(origins).toString()) }
                cache.invalidate()
            }
        } finally {
            asking.set(false)
        }
    }

    /**
     * Runs [save] in the transaction that checks that no linked Device uses other servers. The credential
     * is not part of the state: whoever links a Device holds [linkLock] until both are saved.
     */
    private suspend fun whenTheLinkAllows(origins: List<String>, save: StateTransaction.() -> Unit) {
        val credentialServers = linkedServers()
        store.transaction {
            if (credentialServers != null || config(DEVICE_ID) != null) {
                val current = (storedServerUrls() ?: credentialServers.orEmpty())
                    .map { ServerUrl.parse(it, allowLoopbackHttp)?.origin ?: it }
                if (current != origins) throw BridgeError("server_change_requires_unlink")
            }
            save()
        }
    }

    private fun StateTransaction.storedServerUrls(): List<String>? = config(SERVER_URLS)
        ?.let { JSONArray(it) }
        ?.let { array -> List(array.length()) { array.getString(it) } }
        ?.ifEmpty { null }

    private companion object {
        const val SERVER_URLS = "serverUrls"
        const val DEVICE_ID = "deviceId"
    }
}
