package app.devicecloud.engine.protocol.v1

import app.devicecloud.engine.protocol.v1.Samples.objects
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class ProblemSamplesTest {
    private fun read(case: JSONObject) = ProtocolException.fromResponse(case.getInt("status"), case.getJSONObject("body").toString())

    @Test
    fun a_forbidden_session_kind_keeps_its_code_and_status() {
        val error = read(Samples.problem("session_kind_not_allowed"))

        assertEquals("session_kind_not_allowed", error.code)
        assertEquals(403, error.status)
    }

    @Test
    fun every_problem_keeps_code_status_and_members() {
        for (case in Samples.cases("problems.json")) {
            val error = read(case)

            assertEquals(case.getString("code"), error.code)
            assertEquals(case.getInt("status"), error.status)
            assertNull(Samples.difference(case.getJSONObject("body"), error.problem))
        }
    }

    @Test
    fun a_quota_problem_gives_the_scopes_that_are_short() {
        val case = Samples.cases("problems.json").first { it.getString("code") == "quota_exceeded" }

        val scopes = read(case).problem?.getJSONArray("scopes")?.objects().orEmpty().map { runCatching { QuotaShortfall.fromJson(it) }.getOrNull() }

        assertEquals(listOf(QuotaShortfall("space", 5_000_000_000, 1_000_000_000, 4_000_000_000)), scopes)
    }

    @Test
    fun only_429_and_503_are_retryable_unless_the_problem_says_otherwise() {
        assertTrue(ProtocolException.fromResponse(429, "").retryable)
        assertTrue(ProtocolException.fromResponse(503, "<html>").retryable)
        assertTrue(!ProtocolException.fromResponse(500, "{}").retryable)
        assertTrue(ProtocolException.fromResponse(500, """{"retryable":true}""").retryable)
    }

    @Test
    fun the_error_of_the_token_endpoint_is_its_code() {
        assertEquals("invalid_grant", ProtocolException.fromResponse(400, """{"error":"invalid_grant"}""").code)
    }
}
