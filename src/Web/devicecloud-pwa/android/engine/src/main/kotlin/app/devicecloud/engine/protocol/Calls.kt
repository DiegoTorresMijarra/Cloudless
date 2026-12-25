package app.devicecloud.engine.protocol

import app.devicecloud.engine.http.HttpChannel
import app.devicecloud.engine.protocol.v1.ProtocolException
import okhttp3.HttpUrl
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import org.json.JSONException
import org.json.JSONObject

private val JSON_TYPE = "application/json; charset=utf-8".toMediaType()

internal fun HttpChannel.get(url: HttpUrl): Response = client.newCall(Request.Builder().url(url).build()).executeInterruptibly()

internal fun HttpChannel.post(url: HttpUrl, body: JSONObject?): Response {
    val content = body?.toString()?.toRequestBody(JSON_TYPE) ?: ByteArray(0).toRequestBody()
    return client.newCall(Request.Builder().url(url).post(content).build()).executeInterruptibly()
}

/** The body of a successful answer, which must be the JSON of the contract; closes the answer. */
internal fun <T> Response.read(dto: (JSONObject) -> T): T = use {
    val text = body.string()
    val json = try {
        JSONObject(text)
    } catch (e: JSONException) {
        throw brokenContract("The server answered $code with a body that is not a JSON object.")
    }
    dto(json)
}

internal fun brokenContract(detail: String) = ProtocolException(status = null, code = null, detail = detail)
