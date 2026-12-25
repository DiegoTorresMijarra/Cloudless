package app.devicecloud.engine.http

/** Classification of a request by its path under the server URL (no leading slash). Same rules as `DeviceCloud.Client`. */
internal data class Route(val method: String, val path: String) {
    val isAnonymous get() = path.startsWith("connect/") || path.startsWith(".well-known/")

    val isTus get() = path == "uploads" || path.startsWith("uploads/")

    val isTransfer get() = isTus || path.startsWith("api/uploads/")

    val isBackup get() = path.startsWith("api/backup/")

    /** Carries `DeviceCloud-Protocol` (protocolo-backup.md §2). */
    val carriesProtocol
        get() = (isBackup || isTransfer) && method != "OPTIONS" && !(method == "GET" && path == LIMITS)

    val isCatalog get() = path == "api/agent-releases" || path.startsWith("api/agent-releases/")

    /** The query of the Jobs of the Device: the one of the protocol that probes a server that refused the app (§11). */
    val isJobsQuery get() = method == "GET" && path == "api/backup/device/jobs"

    /** Never repeated by the channel, not even on another URL: the server may or may not have done it. */
    val isNeverRepeated
        get() = (isTus && (method == "POST" || method == "PATCH")) || path.startsWith("connect/") || path == "api/devices/me/unlink"

    /** The closed list of agente-pc.md §13: nothing else is retried. */
    val isRetryable: Boolean
        get() {
            if (method == "GET") return path.startsWith("api/")
            if (method != "POST") return false
            return RETRYABLE_POSTS.matches(path)
        }

    companion object {
        const val LIMITS = "api/backup/protocol"

        private val RETRYABLE_POSTS = Regex(
            "api/backup/runs(/[^/]+/(manifest|replans|complete|cancel|plan/close))?|api/uploads/[^/]+/finalize",
        )
    }
}
