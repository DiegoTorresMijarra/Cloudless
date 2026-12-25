package app.devicecloud.engine.protocol

import app.devicecloud.engine.http.HttpChannel
import app.devicecloud.engine.protocol.v1.AgentReleaseCatalog

/** The version catalog, which is asked without `DeviceCloud-Protocol` and keeps answering after a `426`. */
interface AgentReleaseClient {
    fun getCatalog(): AgentReleaseCatalog
}

class HttpAgentReleaseClient(private val channel: HttpChannel) : AgentReleaseClient {
    override fun getCatalog(): AgentReleaseCatalog =
        channel.get(channel.url("api/agent-releases")).read(AgentReleaseCatalog::fromJson)
}
