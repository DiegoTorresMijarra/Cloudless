package app.devicecloud.backup.bridge

/** A configured server: an origin, never a path (app-android.md §3.4). */
data class ServerUrl(val scheme: String, val host: String, val port: Int?) {
    val authority: String get() = if (port == null) host else "$host:$port"
    val origin: String get() = "$scheme://$authority"

    companion object {
        fun parse(raw: String, allowLoopbackHttp: Boolean): ServerUrl? = null
    }
}
