package app.devicecloud.backup.bridge

import app.devicecloud.engine.platform.EngineStateStore

/** A rejection of the bridge, with a code of app-android.md §9. */
class BridgeError(val code: String) : Exception(code)

fun interface ServerProbe {
    suspend fun responds(serverOrigin: String): Boolean
}

fun interface ServerConfirmation {
    suspend fun confirm(hosts: List<String>): Boolean
}

/**
 * The server URLs of the app (app-android.md §3.4).
 *
 * [linkedServers] returns the servers of the linked Device, or null when the app is not linked.
 */
class ShellConfigurator(
    private val store: EngineStateStore,
    private val linkedServers: suspend () -> List<String>?,
    private val probe: ServerProbe,
    private val confirmation: ServerConfirmation,
    private val allowLoopbackHttp: Boolean,
) {
    suspend fun serverUrls(): List<String> = emptyList()

    suspend fun configure(url: String?, alternativeUrl: String?) = Unit
}
