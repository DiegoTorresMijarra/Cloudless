package app.devicecloud.engine.http

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Rule
import org.junit.Test

class ChannelHeadersTest {
    @get:Rule
    val harness = ChannelHarness()

    private fun sent(method: String, route: String) = run {
        harness.channel.send(method, route)
        harness.server.arrivals.last().request
    }

    @Test
    fun a_protocol_request_carries_protocol_agent_and_authorization() {
        val request = sent("GET", "api/backup/device/jobs")

        assertEquals("1", request.getHeader("DeviceCloud-Protocol"))
        assertEquals("devicecloud-android/1.0.0 (android; arm64)", request.getHeader("DeviceCloud-Agent"))
        assertEquals("Bearer access-1", request.getHeader("Authorization"))
        assertEquals("application/json", request.getHeader("Accept"))
    }

    @Test
    fun the_protocol_header_only_goes_where_it_applies() {
        for (route in listOf("api/uploads/u1/finalize" to "POST", "uploads" to "POST", "uploads/u1" to "HEAD")) {
            assertEquals(route.first, "1", sent(route.second, route.first).getHeader("DeviceCloud-Protocol"))
        }
        for (route in listOf("api/backup/protocol" to "GET", "api/agent-releases" to "GET", "uploads" to "OPTIONS")) {
            val request = sent(route.second, route.first)
            assertNull(route.first, request.getHeader("DeviceCloud-Protocol"))
            assertEquals(route.first, "devicecloud-android/1.0.0 (android; arm64)", request.getHeader("DeviceCloud-Agent"))
        }
    }

    @Test
    fun anonymous_requests_carry_no_token() {
        assertNull(sent("POST", "connect/token").getHeader("Authorization"))
        assertNull(sent("GET", ".well-known/openid-configuration").getHeader("Authorization"))
        assertNull(sent("OPTIONS", "uploads").getHeader("Authorization"))
    }

    @Test
    fun android_abis_are_named_as_the_protocol_does() {
        val names = listOf("armeabi-v7a", "arm64-v8a", "x86_64", "x86")
            .map { AgentIdentity("2.1.0", it).header.substringAfter("android; ").removeSuffix(")") }

        assertEquals(listOf("arm", "arm64", "x64", "x86"), names)
    }

    @Test
    fun only_https_and_loopback_http_in_debug_builds_are_accepted() {
        ServerAddresses("https://cloud.example/base", "https://10.0.0.2:8443/")
        ServerAddresses("http://localhost:8080", allowLoopbackHttp = true)
        for (bad in listOf(
            "http://cloud.example/", "http://192.168.1.2/", "https://user:secret@cloud.example/", "https://cloud.example/?a=1",
            "https://cloud.example/#x",
        )) {
            assertThrows(bad, IllegalArgumentException::class.java) { ServerAddresses(bad, allowLoopbackHttp = true) }
        }
        assertThrows(IllegalArgumentException::class.java) { ServerAddresses("http://127.0.0.1/") }
        assertThrows(IllegalArgumentException::class.java) { ServerAddresses("https://cloud.example/", "http://cloud.example/") }
    }

    @Test
    fun a_server_under_a_path_keeps_it_and_redirects_are_not_followed() {
        val channel = harness.channelTo(harness.server.url + "cloud")
        harness.server.answer(302, "", "Location" to harness.server.url + "elsewhere")

        assertEquals(302, channel.get("api/backup/device/jobs"))
        assertEquals(listOf("/cloud/api/backup/device/jobs"), harness.server.arrivals.map { it.request.path })
        assertEquals("Bearer access-1", harness.server.arrivals.single().request.getHeader("Authorization"))
    }
}
