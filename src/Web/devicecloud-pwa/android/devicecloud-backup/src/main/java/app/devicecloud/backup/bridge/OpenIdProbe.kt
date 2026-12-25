package app.devicecloud.backup.bridge

import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONException
import org.json.JSONObject

/** Checks that a server publishes its OpenID configuration, without following redirects. */
class OpenIdProbe(private val timeoutMillis: Int = 10_000) : ServerProbe {
    override suspend fun responds(serverOrigin: String): Boolean = withContext(Dispatchers.IO) {
        try {
            val connection = URL("$serverOrigin/.well-known/openid-configuration")
                .openConnection() as HttpURLConnection
            try {
                connection.instanceFollowRedirects = false
                connection.connectTimeout = timeoutMillis
                connection.readTimeout = timeoutMillis
                connection.responseCode == HttpURLConnection.HTTP_OK &&
                    connection.inputStream.use(::isOpenIdConfiguration)
            } finally {
                connection.disconnect()
            }
        } catch (_: IOException) {
            false
        }
    }

    private fun isOpenIdConfiguration(body: java.io.InputStream): Boolean {
        val buffer = ByteArray(MAX_BYTES)
        var length = 0
        while (length < buffer.size) {
            val read = body.read(buffer, length, buffer.size - length)
            if (read < 0) break
            length += read
        }
        return try {
            JSONObject(buffer.decodeToString(0, length)).optString("issuer").isNotEmpty()
        } catch (_: JSONException) {
            false
        }
    }

    private companion object {
        const val MAX_BYTES = 64 * 1024
    }
}
