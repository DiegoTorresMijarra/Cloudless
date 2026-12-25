package app.devicecloud.engine.http

import app.devicecloud.engine.protocol.v1.ProtocolHeaders
import app.devicecloud.engine.protocol.v1.ProtocolVersion
import okhttp3.Interceptor
import okhttp3.Response

internal class ProtocolHeadersInterceptor(private val state: ChannelState, private val agent: AgentIdentity) : Interceptor {
    override fun intercept(chain: Interceptor.Chain): Response {
        val request = chain.request()
        val headers = request.newBuilder().header(ProtocolHeaders.AGENT, agent.header)
        if (request.header("Accept") == null) headers.header("Accept", "application/json")
        if (state.route(request)?.carriesProtocol == true) {
            headers.header(ProtocolHeaders.PROTOCOL, ProtocolVersion.CURRENT.toString())
        }
        return chain.proceed(headers.build())
    }
}
