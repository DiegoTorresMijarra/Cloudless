package app.devicecloud.engine.protocol.v1

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class ProtocolParityTest {
    /** How a sample file is read and written back. [ignored] are members the app does not read, each one for a written reason. */
    private class Parity(
        val dto: String,
        val roundTrip: (JSONObject) -> JSONObject,
        val ignored: Set<String> = emptySet(),
    ) {
        fun check(sample: JSONObject): String? = runCatching {
            val expected = JSONObject(sample.toString()).apply { ignored.forEach(::remove) }
            Samples.difference(expected, roundTrip(sample))
        }.getOrElse { it.toString() }?.let { "$dto: $it" }
    }

    private val parities: Map<String, Parity> = mapOf(
        "agent-release-catalog.json" to Parity("AgentReleaseCatalog", { AgentReleaseCatalog.fromJson(it).toJson() }),
        "cancel-run-request.json" to Parity("CancelRunRequest", { CancelRunRequest.fromJson(it).toJson() }),
        "close-plan-request.json" to Parity("ClosePlanRequest", { ClosePlanRequest.fromJson(it).toJson() }),
        "close-plan-response.json" to Parity("ClosePlanResponse", { ClosePlanResponse.fromJson(it).toJson() }),
        "complete-run-request.json" to Parity("CompleteRunRequest", { CompleteRunRequest.fromJson(it).toJson() }),
        "device-jobs-response.json" to Parity("DeviceJobsResponse", { DeviceJobsResponse.fromJson(it).toJson() }),
        // A case is {request, status, body}; the app only writes the request.
        "device-unlink.json" to Parity(
            "UnlinkDeviceRequest",
            { JSONObject().put("request", UnlinkDeviceRequest.fromJson(it.getJSONObject("request")).toJson()) },
            ignored = setOf("status", "body"),
        ),
        "manifest-batch-request.json" to Parity("ManifestBatchRequest", { ManifestBatchRequest.fromJson(it).toJson() }),
        "manifest-batch-response.json" to Parity("ManifestBatchResponse", { ManifestBatchResponse.fromJson(it).toJson() }),
        "open-run-request.json" to Parity("OpenRunRequest", { OpenRunRequest.fromJson(it).toJson() }),
        "pending-uploads-response.json" to Parity("PendingUploadsResponse", { PendingUploadsResponse.fromJson(it).toJson() }),
        "protocol-info.json" to Parity("ProtocolInfo", { ProtocolInfo.fromJson(it).toJson() }),
        "protocol-unsupported.json" to Parity("ProtocolUnsupportedProblem", { ProtocolUnsupportedProblem.fromJson(it).toJson() }),
        "quota-shortfall.json" to Parity("QuotaShortfall", { QuotaShortfall.fromJson(it).toJson() }),
        "replan-request.json" to Parity("ReplanRequest", { ReplanRequest.fromJson(it).toJson() }),
        "replan-response.json" to Parity("ReplanResponse", { ReplanResponse.fromJson(it).toJson() }),
        "run.json" to Parity("RunDto", { RunDto.fromJson(it).toJson() }),
        "run-report.json" to Parity("RunReport", { RunReport.fromJson(it).toJson() }),
        "upload-finalize.json" to Parity(
            "UploadFinalizeResponse",
            { JSONObject().put("status", it.getInt("status")).put("body", UploadFinalizeResponse.fromJson(it.getJSONObject("body")).toJson()) },
        ),
        // protocol-v1/README.md: these two are of the server's endpoint and the clients of the protocol ignore them.
        "upload-status.json" to Parity("UploadStatus", { UploadStatus.fromJson(it).toJson() }, ignored = setOf("finalName", "isCurrent")),
    )

    /** Samples without a DTO here, with the reason. */
    private val excluded: Map<String, String> = mapOf(
        "README.md" to "not a sample",
        "constants.json" to "ProtocolConstantsTest",
        "problems.json" to "ProblemSamplesTest",
        "restore-listing-request.json" to "the app does not restore (cliente-dotnet.md is the client of restore)",
        "restore-listing-response.json" to "the app does not restore",
        "restore-roots-response.json" to "the app does not restore",
        "restore-versions-response.json" to "the app does not restore",
    )

    @Test
    fun every_file_of_the_folder_is_covered() {
        assertEquals(Samples.names(), parities.keys + excluded.keys)
    }

    @Test
    fun every_sample_is_read_and_written_with_the_same_content() {
        val failures = parities.flatMap { (file, parity) ->
            Samples.cases(file).mapIndexedNotNull { index, sample -> parity.check(sample)?.let { "$file[$index] $it" } }
        }

        assertEquals(emptyList<String>(), failures)
    }

    @Test
    fun a_new_member_that_the_dto_does_not_know_fails_the_parity_naming_the_dto() {
        val parity = parities.getValue("open-run-request.json")
        val sample = Samples.cases("open-run-request.json").first()
        assertNull(parity.check(sample))

        val failure = parity.check(JSONObject(sample.toString()).put("priority", 1))

        assertNotNull(failure)
        assertTrue(failure, failure!!.startsWith("OpenRunRequest: ") && "priority" in failure)
    }

    @Test
    fun a_missing_mandatory_member_is_a_protocol_error_naming_the_dto() {
        val sample = Samples.cases("open-run-request.json").first().apply { remove("jobId") }

        val error = runCatching { OpenRunRequest.fromJson(sample) }.exceptionOrNull()

        assertTrue("$error", error is ProtocolException && "OpenRunRequest" in error.message!! && "jobId" in error.message!!)
    }

    @Test
    fun unknown_members_of_a_jobs_response_are_ignored() {
        val sample = Samples.cases("device-jobs-response.json").first()
        val extended = JSONObject(sample.toString()).put("somethingNew", JSONObject().put("a", 1))
        extended.getJSONArray("jobs").getJSONObject(0).put("priority", "high")

        val outcome = runCatching { DeviceJobsResponse.fromJson(extended) to DeviceJobsResponse.fromJson(sample) }

        assertNull("${outcome.exceptionOrNull()}", outcome.exceptionOrNull())
        assertEquals(outcome.getOrThrow().second, outcome.getOrThrow().first)
    }
}
