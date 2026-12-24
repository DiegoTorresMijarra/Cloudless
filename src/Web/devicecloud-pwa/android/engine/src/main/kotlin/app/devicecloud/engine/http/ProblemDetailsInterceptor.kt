package app.devicecloud.engine.http

import app.devicecloud.engine.protocol.v1.ProtocolException
import okhttp3.Interceptor
import okhttp3.Response

/** Turns error responses into [ProtocolException]; `426` closes the channel. */
internal class ProblemDetailsInterceptor(private val state: ChannelState, private val clock: ChannelClock) : Interceptor {
    override fun intercept(chain: Interceptor.Chain): Response {
        state.throwIfUnsupported(state.route(chain.request()))
        val response = chain.proceed(chain.request())
        if (response.code < 400) return response

        val error = response.use {
            ProtocolException.fromResponse(it.code, it.body.string(), it.retryAfter(clock), it.header("Location"))
        }
        if (error.status == 426) state.unsupported = error
        throw error
    }
}
