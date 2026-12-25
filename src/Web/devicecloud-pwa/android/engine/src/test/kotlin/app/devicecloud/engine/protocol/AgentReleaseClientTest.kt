package app.devicecloud.engine.protocol

import app.devicecloud.engine.http.ChannelHarness
import app.devicecloud.engine.http.fails
import app.devicecloud.engine.protocol.v1.Samples
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Rule
import org.junit.Test

class AgentReleaseClientTest {
    @get:Rule
    val harness = ChannelHarness()

    @Test
    fun the_catalog_answers_without_protocol_header_when_the_protocol_is_unsupported() {
        val catalog = Samples.cases("agent-release-catalog.json")[0]
        harness.server.answer(426, Samples.problem("protocol_unsupported").getJSONObject("body").toString())
        harness.server.answer(200, catalog.toString())
        harness.channel.fails("GET", "api/backup/device/jobs")
        assertNotNull(harness.channel.protocolUnsupported)

        val result = runCatching { HttpAgentReleaseClient(harness.channel).getCatalog() }
            .getOrElse { throw AssertionError("The catalog failed: $it", it) }

        assertNull(Samples.difference(catalog, result.toJson()))
        assertEquals("apk", result.packages.first { it.os == "android" }.kind)
        val request = harness.server.arrivals.last().request
        assertEquals("GET /api/agent-releases", "${request.method} ${request.path}")
        assertNull(request.getHeader("DeviceCloud-Protocol"))
    }
}
