package app.devicecloud.engine.http

/** What the channel needs from the session of the Device (0229). Both calls run on the thread of the request. */
interface SessionTokens {
    /** The current access token; throws an `IOException` when there is no session. */
    fun accessToken(): String

    /** A new token after the server answered `401` to [rejected], or null when there is none to get. */
    fun refreshAccessToken(rejected: String): String?

    /** The server answered `401` again to [token], the one [refreshAccessToken] had just given. */
    fun rejectedAfterRefresh(token: String) = Unit
}
