package app.devicecloud.engine.protocol.v1

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class ContentHashTest {
    private val hex = "0123456789abcdef".repeat(4)

    @Test
    fun a_well_formed_hash_keeps_its_hex_digits_and_its_text() {
        val hash = ContentHash.parse("sha256:$hex")

        assertEquals(hex, hash.hex)
        assertEquals("sha256:$hex", hash.toString())
    }

    @Test
    fun anything_else_is_a_protocol_error() {
        val malformed = listOf(
            "sha256:ABC", "sha256:${hex.uppercase()}", "SHA256:$hex", hex, "sha256:${hex}0", "sha256:${hex.dropLast(1)}g", "",
        )

        for (text in malformed) {
            val error = runCatching { ContentHash.parse(text) }.exceptionOrNull()
            assertTrue("'$text' gave $error", error is ProtocolException && error.code == "invalid_hash")
        }
    }

    @Test
    fun a_malformed_hash_in_a_response_is_rejected() {
        val sample = Samples.cases("pending-uploads-response.json").first()
        sample.getJSONArray("items").getJSONObject(0).put("sha256", "sha256:ABC")

        val error = runCatching { PendingUploadsResponse.fromJson(JSONObject(sample.toString())) }.exceptionOrNull()

        assertTrue("$error", error is ProtocolException && error.code == "invalid_hash")
    }
}
