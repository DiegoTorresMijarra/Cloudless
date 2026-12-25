package app.devicecloud.engine.update

import app.devicecloud.engine.protocol.v1.ContentHash
import java.security.MessageDigest
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.RecordedRequest
import okio.Buffer

val APK_BYTES: ByteArray = ByteArray(64 * 1024) { (it * 31).toByte() }

fun hashOf(bytes: ByteArray) = ContentHash.parse(
    "sha256:" + MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) },
)

fun offerOf(bytes: ByteArray = APK_BYTES, version: String = "1.1.0") =
    UpdateOffer(version, 10100, "devicecloud-$version.apk", bytes.size.toLong(), hashOf(bytes))

fun bytesResponse(bytes: ByteArray, code: Int = 200) = MockResponse().setResponseCode(code).setBody(Buffer().write(bytes))

/** Serves [bytes] honouring `Range: bytes=n-`. */
fun rangeServer(bytes: ByteArray): (RecordedRequest) -> MockResponse = { request ->
    val from = request.getHeader("Range")?.removePrefix("bytes=")?.removeSuffix("-")?.toInt()
    if (from == null) {
        bytesResponse(bytes)
    } else {
        bytesResponse(bytes.copyOfRange(from, bytes.size), 206)
            .addHeader("Content-Range", "bytes $from-${bytes.size - 1}/${bytes.size}")
    }
}
