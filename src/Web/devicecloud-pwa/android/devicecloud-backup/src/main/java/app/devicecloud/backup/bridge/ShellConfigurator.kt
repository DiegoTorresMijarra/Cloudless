package app.devicecloud.backup.bridge

import app.devicecloud.engine.platform.EngineStateStore
import java.util.concurrent.atomic.AtomicBoolean
import kotlinx.coroutines.sync.Mutex
import org.json.JSONArray

/** A rejection of the bridge, with a code of app-android.md §9. */
class BridgeError(val code: String) : Exception(code)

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
class ServerUrlCache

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
) {
    private val configuring = AtomicBoolean()

    suspend fun serverUrls(): List<String> {
        val stored = store.transaction { config(SERVER_URLS) }
            ?.let { JSONArray(it) }
            ?.let { array -> List(array.length()) { array.getString(it) } }
        // The state can be rebuilt empty; the credential keeps the servers of the linked Device.
        return stored?.ifEmpty { null } ?: linkedServers().orEmpty()
    }

    /** Throws [BridgeError]. Only one call runs at a time, so dialogs never stack. */
    suspend fun configure(url: String?, alternativeUrl: String?) {
        if (!configuring.compareAndSet(false, true)) throw BridgeError("cancelled_by_user")
        try {
            val servers = listOfNotNull(url.orEmpty(), alternativeUrl?.ifEmpty { null })
                .map { ServerUrl.parse(it, allowLoopbackHttp) ?: throw BridgeError("invalid_server_url") }
                .distinct()
            val origins = servers.map { it.origin }
            requireSameServersWhenLinked(origins)
            // The alternative may only be reachable from another network, and the other way round.
            if (origins.none { probe.responds(it) }) throw BridgeError("server_not_reachable")
            if (!confirmation.confirm(servers.map { ServerToConfirm(it.authority, true) })) throw BridgeError("cancelled_by_user")
            requireSameServersWhenLinked(origins)
            store.transaction { putConfig(SERVER_URLS, JSONArray(origins).toString()) }
        } finally {
            configuring.set(false)
        }
    }

    private suspend fun requireSameServersWhenLinked(origins: List<String>) {
        val linked = linkedServers() != null || store.transaction { config(DEVICE_ID) } != null
        if (!linked) return
        val current = serverUrls().map { ServerUrl.parse(it, allowLoopbackHttp)?.origin ?: it }
        if (current != origins) throw BridgeError("server_change_requires_unlink")
    }

    private companion object {
        const val SERVER_URLS = "serverUrls"
        const val DEVICE_ID = "deviceId"
    }
}
