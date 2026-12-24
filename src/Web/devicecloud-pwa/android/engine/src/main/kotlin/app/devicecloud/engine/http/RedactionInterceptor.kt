package app.devicecloud.engine.http

import java.io.IOException
import okhttp3.HttpUrl
import okhttp3.Interceptor
import okhttp3.Response

/**
 * The only place of the channel that writes about requests: the method, the address without secret values and the status or the kind
 * of failure. Never headers or bodies, where the tokens, the link code and the tus metadata travel.
 */
internal class RedactionInterceptor(private val log: (String) -> Unit) : Interceptor {
    override fun intercept(chain: Interceptor.Chain): Response {
        val request = chain.request()
        val target = "${request.method} ${redact(request.url)}"
        try {
            val response = chain.proceed(request)
            log("$target -> ${response.code}")
            return response
        } catch (e: IOException) {
            log("$target failed: ${e.javaClass.simpleName}")
            throw e
        }
    }

    private fun redact(url: HttpUrl): String {
        val address = url.newBuilder().username("").password("").query(null).fragment(null).build().toString()
        val query = url.encodedQuery ?: return address
        return address + "?" + query.split('&').joinToString("&") { parameter ->
            val name = parameter.substringBefore('=')
            if (name.lowercase() in SECRET_PARAMETERS) "$name=***" else parameter
        }
    }

    private companion object {
        val SECRET_PARAMETERS = setOf("access_token", "refresh_token", "link_code", "code", "token")
    }
}
