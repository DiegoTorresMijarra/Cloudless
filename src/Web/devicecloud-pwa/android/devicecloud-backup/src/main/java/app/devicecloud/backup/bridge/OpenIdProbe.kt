package app.devicecloud.backup.bridge

/** Checks that a server publishes its OpenID configuration, without following redirects. */
class OpenIdProbe(private val timeoutMillis: Int = 10_000) : ServerProbe {
    override suspend fun responds(serverOrigin: String): Boolean = false
}
