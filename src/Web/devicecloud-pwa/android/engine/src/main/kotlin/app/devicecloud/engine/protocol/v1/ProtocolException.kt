package app.devicecloud.engine.protocol.v1

import java.io.IOException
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
        fun fromResponse(status: Int, body: String, retryAfter: Duration? = null, location: String? = null): ProtocolException =
            ProtocolException(status, null)
    }
}
