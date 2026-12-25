package app.devicecloud.engine.http

import app.devicecloud.engine.protocol.v1.ProtocolException
import okhttp3.Interceptor
import okhttp3.Response

/** Turns error responses into [ProtocolException]; `426` closes the channel. */
internal class ProblemDetailsInterceptor(private val state: ChannelState, private val clock: ChannelClock) : Interceptor {
    override fun intercept(chain: Interceptor.Chain): Response {
        val route = state.route(chain.request())
        state.throwIfUnsupported(route)
        val response = chain.proceed(chain.request())
        if (response.code < 400) {
            // A redirection or a portal on the way is not the server taking the request.
            // A `304` is an answer of the server to the query of Jobs.
            if (response.isSuccessful || response.code == 304) state.answered(route)
            return response
        }

        val error = response.use {
            ProtocolException.fromResponse(it.code, it.body.string(), it.retryAfter(clock), it.header("Location"))
        }
        if (error.status == 426) state.refused(error)
        throw error
    }
}
