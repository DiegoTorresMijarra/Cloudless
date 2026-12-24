package app.devicecloud.engine.protocol.v1

import java.io.IOException
import org.json.JSONException
import org.json.JSONObject
import kotlin.time.Duration

/**
 * An error of the protocol: an error response of the server, or a payload that breaks the contract ([status] is null then).
 * [code] may be unknown to this client or absent: then [status] decides what it means.
 */
class ProtocolException(
    val status: Int?,
    val code: String?,
    val retryable: Boolean = false,
    val retryAfter: Duration? = null,
    val problem: JSONObject? = null,
    val location: String? = null,
    detail: String? = null,
) : IOException(detail ?: "The server answered $status (${code ?: "no code"}).") {
    companion object {
        /** Reads a Problem Details body, or the OAuth error of the token endpoint. A body that is neither leaves the status alone. */
        fun fromResponse(status: Int, body: String, retryAfter: Duration? = null, location: String? = null): ProtocolException {
            val problem = try {
                JSONObject(body)
            } catch (e: JSONException) {
                null
            }
            val code = problem?.opt("code") as? String ?: problem?.opt("error") as? String
            val retryable = problem?.opt("retryable") as? Boolean ?: (status == 429 || status == 503)
            return ProtocolException(status, code, retryable, retryAfter, problem, location)
        }
    }
}
