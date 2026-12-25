package app.devicecloud.engine.protocol

import app.devicecloud.engine.protocol.v1.ContentHash
import app.devicecloud.engine.http.ChannelHarness
import app.devicecloud.engine.protocol.v1.CancelRunRequest
import app.devicecloud.engine.protocol.v1.ClosePlanRequest
import app.devicecloud.engine.protocol.v1.CompleteRunRequest
import app.devicecloud.engine.protocol.v1.ManifestBatchRequest
import app.devicecloud.engine.protocol.v1.OpenRunRequest
import app.devicecloud.engine.protocol.v1.ProtocolException
import app.devicecloud.engine.protocol.v1.QuotaShortfall
import app.devicecloud.engine.protocol.v1.ReplanRequest
import app.devicecloud.engine.protocol.v1.Samples
import app.devicecloud.engine.protocol.v1.Samples.objects
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

private const val RUN = "01964f2a-7c00-7000-8000-000000000001"

/** The answer of a call that must succeed, so that a failure shows as an assertion. */
private fun <T> answerOf(call: () -> T): T =
    runCatching(call).getOrElse { throw AssertionError("The call failed: $it", it) }

private fun failureOf(call: () -> Any?): ProtocolException {
    val outcome = runCatching(call)
    return outcome.exceptionOrNull() as? ProtocolException
        ?: throw AssertionError("Expected a ProtocolException, got ${outcome.exceptionOrNull() ?: outcome.getOrNull()}")
}

class BackupProtocolClientTest {
    @get:Rule
    val harness = ChannelHarness()

    private val client by lazy { HttpBackupProtocolClient(harness.channel) }

    private fun answerProblem(code: String) {
        val problem = Samples.problem(code)
        val headers = problem.getJSONObject("headers")
        harness.server.answer(
            problem.getInt("status"),
            problem.getJSONObject("body").toString(),
            *headers.keys().asSequence().map { name -> (name as String) to headers.getString(name) }.toList().toTypedArray(),
        )
    }

    private fun assertRequest(index: Int, method: String, path: String, body: JSONObject? = null) {
        val arrival = harness.server.arrivals[index]
        assertEquals("$method $path", "${arrival.request.method} ${arrival.request.path}")
        assertEquals("1", arrival.request.getHeader("DeviceCloud-Protocol"))
        if (body != null) assertNull(Samples.difference(body, JSONObject(arrival.body)))
    }

    private fun sample(name: String, index: Int = 0) = Samples.cases(name)[index]

    @Test
    fun protocol_info_is_read() {
        harness.server.answer(200, sample("protocol-info.json").toString())

        val info = answerOf { client.getProtocol() }

        assertNull(Samples.difference(sample("protocol-info.json"), info.toJson()))
        assertEquals("/api/backup/protocol", harness.server.arrivals[0].request.path)
    }

    @Test
    fun jobs_are_read_with_their_etag() {
        harness.server.answer(200, sample("device-jobs-response.json").toString(), "ETag" to "\"abc\"")

        val result = answerOf { client.getJobs(null) }

        val modified = result as? JobsResult.Modified ?: throw AssertionError("Expected the Jobs, got $result")
        assertEquals("\"abc\"", modified.etag)
        assertNull(Samples.difference(sample("device-jobs-response.json"), modified.value.toJson()))
        assertRequest(0, "GET", "/api/backup/device/jobs")
        assertNull(harness.server.arrivals[0].request.getHeader("If-None-Match"))
    }

    @Test
    fun unchanged_jobs_are_not_modified_and_the_etag_is_kept() {
        harness.server.answer(304, "")

        val result = answerOf { client.getJobs("\"abc\"") }

        assertEquals(JobsResult.NotModified("\"abc\""), result)
        assertEquals("\"abc\"", harness.server.arrivals[0].request.getHeader("If-None-Match"))
    }

    @Test
    fun a_run_is_opened_and_read() {
        harness.server.answer(201, sample("run.json").toString())
        harness.server.answer(200, sample("run.json").toString())
        val request = OpenRunRequest.fromJson(sample("open-run-request.json"))

        val opened = answerOf { client.openRun(request) }
        val read = answerOf { client.getRun(RUN) }

        assertNull(Samples.difference(sample("run.json"), opened.toJson()))
        assertNull(Samples.difference(sample("run.json"), read.toJson()))
        assertRequest(0, "POST", "/api/backup/runs", sample("open-run-request.json"))
        assertRequest(1, "GET", "/api/backup/runs/$RUN")
    }

    @Test
    fun a_batch_of_the_manifest_is_sent() {
        harness.server.answer(200, sample("manifest-batch-response.json").toString())

        val response = answerOf { client.submitBatch(RUN, ManifestBatchRequest.fromJson(sample("manifest-batch-request.json"))) }

        assertNull(Samples.difference(sample("manifest-batch-response.json"), response.toJson()))
        assertRequest(0, "POST", "/api/backup/runs/$RUN/manifest", sample("manifest-batch-request.json"))
    }

    @Test
    fun closing_the_plan_gives_linking_and_then_uploading() {
        harness.server.answer(202, """{"phase":"linking","linked":2000,"remaining":500}""")
        harness.server.answer(
            200,
            """{"phase":"uploading","pendingUploads":7,"convertedToUpload":1,""" +
                """"deletions":{"trashed":2,"pendingConfirmation":0,"notFound":1}}""",
        )
        val request = ClosePlanRequest.fromJson(sample("close-plan-request.json"))

        val first = answerOf { client.closePlan(RUN, request) }
        val second = answerOf { client.closePlan(RUN, request) }

        assertEquals(ClosePlanOutcome.Linking(2000, 500), first)
        val uploading = second as? ClosePlanOutcome.Uploading ?: throw AssertionError("Expected Uploading, got $second")
        assertEquals(7, uploading.pendingUploads)
        assertEquals(1, uploading.convertedToUpload)
        assertEquals(2, uploading.deletions?.trashed)
        assertRequest(0, "POST", "/api/backup/runs/$RUN/plan/close", sample("close-plan-request.json"))
        assertRequest(1, "POST", "/api/backup/runs/$RUN/plan/close", sample("close-plan-request.json"))
    }

    @Test
    fun a_plan_that_does_not_fit_gives_the_scopes_and_is_not_repeated() {
        answerProblem("quota_exceeded")

        val outcome = answerOf { client.closePlan(RUN, ClosePlanRequest.fromJson(sample("close-plan-request.json"))) }

        assertEquals(
            ClosePlanOutcome.QuotaExceeded(listOf(QuotaShortfall("space", 5_000_000_000, 1_000_000_000, 4_000_000_000))),
            outcome,
        )
        assertEquals(1, harness.server.arrivals.size)
    }

    @Test
    fun an_incomplete_plan_says_what_was_received() {
        answerProblem("plan_incomplete")

        val outcome = answerOf { client.closePlan(RUN, ClosePlanRequest.fromJson(sample("close-plan-request.json"))) }

        val incomplete = outcome as? ClosePlanOutcome.Incomplete ?: throw AssertionError("Expected Incomplete, got $outcome")
        assertEquals(3, incomplete.expected.batchCount)
        assertEquals(4000, incomplete.received.entryCount)
    }

    @Test
    fun an_unknown_plan_phase_breaks_the_contract() {
        harness.server.answer(200, """{"phase":"polishing"}""")

        val error = failureOf { client.closePlan(RUN, ClosePlanRequest.fromJson(sample("close-plan-request.json"))) }

        assertEquals(ProtocolFailure.INVALID_ANSWER, error.failure)
    }

    @Test
    fun the_pending_uploads_follow_the_cursor_as_they_are_consumed() {
        val items = sample("pending-uploads-response.json").getJSONArray("items").objects()
        harness.server.answer(200, JSONObject().put("items", JSONArray(listOf(items[0]))).put("nextCursor", "a b&c").toString())
        harness.server.answer(200, JSONObject().put("items", JSONArray(listOf(items[0]))).put("nextCursor", JSONObject.NULL).toString())

        val pending = answerOf { client.listPendingUploads(RUN) }.iterator()

        assertEquals(0, harness.server.arrivals.size)
        assertNull(Samples.difference(items[0], answerOf { pending.next() }.toJson()))
        assertEquals(1, harness.server.arrivals.size)
        answerOf { pending.next() }
        assertEquals(false, pending.hasNext())
        assertRequest(0, "GET", "/api/backup/runs/$RUN/uploads")
        assertEquals("a b&c", harness.server.arrivals[1].request.requestUrl?.queryParameter("cursor"))
    }

    /** The real server sends the stored digest without its prefix; the .NET agent takes both (RunUploader). */
    @Test
    fun a_pending_upload_with_a_bare_digest_is_read() {
        val item = sample("pending-uploads-response.json").getJSONArray("items").getJSONObject(0)
        val hex = item.getString("sha256").removePrefix(ContentHash.PREFIX)
        item.put("sha256", hex)
        harness.server.answer(200, JSONObject().put("items", JSONArray(listOf(item))).put("nextCursor", JSONObject.NULL).toString())

        val read = runCatching { client.listPendingUploads(RUN).single() }

        assertEquals(ContentHash.PREFIX + hex, read.getOrNull()?.sha256?.toString())
    }

    @Test
    fun a_file_is_planned_again() {
        harness.server.answer(200, sample("replan-response.json").toString())

        val response = answerOf { client.replan(RUN, ReplanRequest.fromJson(sample("replan-request.json"))) }

        assertNull(Samples.difference(sample("replan-response.json"), response.toJson()))
        assertRequest(0, "POST", "/api/backup/runs/$RUN/replans", sample("replan-request.json"))
    }

    @Test
    fun a_run_is_completed_and_another_cancelled() {
        harness.server.answer(200, sample("run-report.json").toString())
        harness.server.answer(204, "")

        val report = answerOf { client.complete(RUN, CompleteRunRequest.fromJson(sample("complete-run-request.json"))) }
        answerOf { client.cancel(RUN, CancelRunRequest.fromJson(sample("cancel-run-request.json"))) }

        assertNull(Samples.difference(sample("run-report.json"), report.toJson()))
        assertRequest(0, "POST", "/api/backup/runs/$RUN/complete", sample("complete-run-request.json"))
        assertRequest(1, "POST", "/api/backup/runs/$RUN/cancel", sample("cancel-run-request.json"))
    }

    @Test
    fun the_state_of_an_upload_is_read_in_every_state_of_the_samples() {
        for (case in Samples.cases("upload-status.json")) {
            harness.server.answer(200, case.toString())

            val status = answerOf { client.getUpload("a1/b2") }

            assertEquals(case.getString("state"), status.state)
            assertEquals(case.getLong("offset"), status.offset)
        }
        assertRequest(0, "GET", "/api/uploads/a1%2Fb2")
    }

    @Test
    fun finalizing_an_upload_returns_its_whole_state() {
        val committed = Samples.cases("upload-status.json").first { it.getString("state") == "committed" }
        for (case in Samples.cases("upload-finalize.json")) {
            harness.server.answer(case.getInt("status"), case.getJSONObject("body").toString())
            harness.server.answer(200, committed.toString())

            assertEquals("committed", answerOf { client.finalizeUpload("u1") }.state)
        }
        assertRequest(0, "POST", "/api/uploads/u1/finalize")
        assertRequest(1, "GET", "/api/uploads/u1")
    }

    @Test
    fun a_job_without_authorization_is_not_repeated() {
        answerProblem("job_not_authorized")

        val error = failureOf { client.openRun(OpenRunRequest.fromJson(sample("open-run-request.json"))) }

        assertEquals(ProtocolFailure.JOB_NOT_AUTHORIZED, error.failure)
        assertEquals(1, harness.server.arrivals.size)
    }

    @Test
    fun a_conflict_with_an_unknown_code_is_a_generic_conflict() {
        harness.server.answer(409, """{"status":409,"code":"something_new"}""")

        val error = failureOf { client.openRun(OpenRunRequest.fromJson(sample("open-run-request.json"))) }

        assertEquals(ProtocolFailure.CONFLICT, error.failure)
        assertEquals("something_new", error.code)
    }

    @Test
    fun every_problem_of_the_samples_that_is_of_the_protocol_has_its_own_failure() {
        val codes = app.devicecloud.engine.protocol.v1.ProtocolErrorCodes.ALL.values -
            setOf("file_changing", "client_source_not_found")
        val failures = answerOf { codes.map { ProtocolFailure.of(400, it).code } }

        assertEquals(codes.toList(), failures)
        assertTrue(Samples.cases("problems.json").map { it.getString("code") }.containsAll(listOf("upload_finalizing", "upload_not_received")))
        assertEquals(ProtocolFailure.UPLOAD_FINALIZING, answerOf { ProtocolFailure.of(409, "upload_finalizing") })
    }

    @Test
    fun without_a_known_code_the_status_decides() {
        val expected = mapOf(
            400 to ProtocolFailure.INVALID_REQUEST,
            401 to ProtocolFailure.UNAUTHORIZED,
            403 to ProtocolFailure.FORBIDDEN,
            404 to ProtocolFailure.NOT_FOUND,
            409 to ProtocolFailure.CONFLICT,
            410 to ProtocolFailure.GONE,
            413 to ProtocolFailure.TOO_LARGE,
            418 to ProtocolFailure.INVALID_REQUEST,
            429 to ProtocolFailure.THROTTLED,
            500 to ProtocolFailure.SERVER_ERROR,
            503 to ProtocolFailure.UNAVAILABLE,
        )

        assertEquals(expected, answerOf { expected.keys.associateWith { ProtocolFailure.of(it, null) } })
        assertEquals(ProtocolFailure.INVALID_ANSWER, answerOf { ProtocolFailure.of(null, null) })
    }

    @Test
    fun an_answer_that_is_not_json_breaks_the_contract() {
        harness.server.answer(200, "<html>")

        val error = failureOf { client.getRun(RUN) }

        assertEquals(ProtocolFailure.INVALID_ANSWER, error.failure)
    }
}
