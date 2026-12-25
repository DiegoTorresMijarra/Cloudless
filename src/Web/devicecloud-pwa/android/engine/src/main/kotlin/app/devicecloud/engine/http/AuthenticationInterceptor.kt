package app.devicecloud.engine.http

import java.io.IOException
import java.util.concurrent.atomic.AtomicBoolean
import okhttp3.Interceptor
import okhttp3.Request
import okhttp3.Response

/** Set on a request whose failure comes from [SessionTokens] and not from the server. */
internal class SessionFailed : AtomicBoolean()

/** Set on a request that already carries its own `Authorization` and handles its `401` itself. */
internal object OwnToken

/** Adds the access token; a `401` gets one new token and, unless the request is never repeated, one resend. */
internal class AuthenticationInterceptor(private val state: ChannelState, private val session: SessionTokens) : Interceptor {
    override fun intercept(chain: Interceptor.Chain): Response {
        val request = chain.request()
        val route = state.route(request)
        if (route == null || route.isAnonymous || request.method == "OPTIONS" || request.tag(OwnToken::class.java) != null) return chain.proceed(request)

        val token = ofSession(request) { session.accessToken() }
        val response = chain.proceed(request.authorized(token))
        if (response.code != 401) return response

        val renewed = try {
            ofSession(request) { session.refreshAccessToken(token) }
        } catch (e: IOException) {
            response.close()
            throw e
        }
        if (renewed == null || route.isNeverRepeated || request.body?.isOneShot() == true) return response
        response.close()
        val second = chain.proceed(request.authorized(renewed))
        if (second.code == 401) {
            try {
                ofSession(request) { session.rejectedAfterRefresh(renewed) }
            } catch (e: IOException) {
                second.close()
                throw e
            }
        }
        return second
    }

    /** A failure of the session is not a network error of this request: retrying it could repeat a `connect/token`. */
    private fun <T> ofSession(request: Request, call: () -> T): T = try {
        call()
    } catch (e: IOException) {
        request.tag(SessionFailed::class.java)?.set(true)
        throw e
    }

    private fun Request.authorized(token: String) = newBuilder().header("Authorization", "Bearer $token").build()
}
