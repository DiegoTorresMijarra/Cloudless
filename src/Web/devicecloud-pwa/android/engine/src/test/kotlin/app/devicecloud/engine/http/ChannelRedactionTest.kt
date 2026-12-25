package app.devicecloud.engine.http

import okhttp3.FormBody
import okhttp3.Request
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class ChannelRedactionTest {
    @get:Rule
    val harness = ChannelHarness()

    private val secrets = listOf("refresh-secret", "access-secret", "link-secret", "bWV0YS1zZWNyZXQ=", "code-secret")

    private fun assertNothingSecret() {
        assertTrue("the exchange was logged", harness.log.isNotEmpty())
        for (line in harness.log) {
            for (secret in secrets + listOf("Authorization", "Bearer")) {
                assertTrue("$secret in: $line", secret !in line)
            }
        }
    }

    @Test
    fun exchanging_a_refresh_token_leaves_no_secret_in_the_log() {
        harness.server.answer(200, """{"access_token":"access-secret","refresh_token":"refresh-secret"}""")
        val form = FormBody.Builder().add("grant_type", "refresh_token").add("refresh_token", "refresh-secret").build()

        harness.channel.client.newCall(Request.Builder().url(harness.channel.url("connect/token")).post(form).build())
            .execute().close()

        assertNothingSecret()
        assertEquals(listOf("POST ${harness.server.url}connect/token -> 200"), harness.log)
    }

    @Test
    fun tokens_metadata_and_secret_parameters_are_never_written() {
        harness.session.token = "access-secret"
        harness.server.answer(400, """{"error":"invalid_grant","error_description":"refresh-secret"}""")
        val request = Request.Builder()
            .url(harness.channel.url("uploads?access_token=access-secret&link_code=link-secret&code=code-secret&x=1"))
            .header("Upload-Metadata", "path bWV0YS1zZWNyZXQ=")
            .post(okhttp3.RequestBody.create(null, ""))
            .build()

        val error = runCatching { harness.channel.client.newCall(request).execute().close() }.exceptionOrNull()

        assertNothingSecret()
        assertTrue(harness.log.single().endsWith("uploads?access_token=***&link_code=***&code=***&x=1 -> 400"))
        assertTrue("message: $error", error != null && secrets.none { it in error.toString() })
    }

    @Test
    fun a_network_failure_is_logged_without_secrets() {
        val channel = harness.channelTo(harness.deadUrl())

        channel.breaks("POST", "connect/token?refresh_token=refresh-secret")

        assertNothingSecret()
        assertTrue(harness.log.single(), harness.log.single().contains("connect/token?refresh_token=*** failed: "))
    }
}
