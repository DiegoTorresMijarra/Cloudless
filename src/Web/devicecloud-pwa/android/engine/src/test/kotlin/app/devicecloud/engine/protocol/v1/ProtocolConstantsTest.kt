package app.devicecloud.engine.protocol.v1

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Test

class ProtocolConstantsTest {
    private val constants = Samples.constants()

    private fun group(name: String): Map<String, String> {
        val group: JSONObject = constants.getJSONObject(name)
        return group.keys().asSequence().map { it as String }.associateWith(group::getString)
    }

    @Test
    fun every_group_of_constants_is_the_one_of_the_contracts() {
        val mine = mapOf(
            "protocolHeaders" to ProtocolHeaders.ALL,
            "tusMetadataKeys" to TusMetadataKeys.ALL,
            "fileEntryResults" to FileEntryResults.ALL,
            "deletionEntryResults" to DeletionEntryResults.ALL,
            "manifestEntryErrorCodes" to ManifestEntryErrorCodes.ALL,
            "protocolErrorCodes" to ProtocolErrorCodes.ALL,
            "clientIssueCodes" to ClientIssueCodes.ALL,
            "uploadResults" to UploadResults.ALL,
        )

        assertEquals(
            constants.keys().asSequence().map { it as String }.toSet(),
            mine.keys + "protocolVersion" + "contentHash",
        )
        mine.forEach { (name, values) -> assertEquals(name, group(name), values) }
    }

    @Test
    fun the_protocol_version_and_the_hash_format_are_the_ones_of_the_contracts() {
        val version = constants.getJSONObject("protocolVersion")
        assertEquals(version.getInt("current"), ProtocolVersion.CURRENT)
        assertEquals(version.getInt("minimum"), ProtocolVersion.MINIMUM)
        val hash = constants.getJSONObject("contentHash")
        assertEquals(hash.getString("prefix"), ContentHash.PREFIX)
        assertEquals(hash.getInt("hexLength"), ContentHash.HEX_LENGTH)
    }
}
