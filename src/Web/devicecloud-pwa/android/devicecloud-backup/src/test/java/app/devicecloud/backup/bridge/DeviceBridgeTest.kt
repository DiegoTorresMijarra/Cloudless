package app.devicecloud.backup.bridge

import app.devicecloud.engine.platform.RunProgress
import kotlinx.coroutines.channels.BufferOverflow
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.MutableSharedFlow
import java.time.Instant
import java.net.ServerSocket
import java.io.IOException
import app.devicecloud.engine.platform.StoredCredential
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.http.AgentIdentity
import app.devicecloud.engine.http.ServerAddresses
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.JobCopy
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.StatusNote
import app.devicecloud.engine.platform.fakes.FakeDeviceConditions
import app.devicecloud.engine.platform.fakes.FakeEngineClock
import app.devicecloud.engine.platform.fakes.InMemoryCredentialStore
import app.devicecloud.engine.platform.fakes.InMemoryEngineStateStore
import app.devicecloud.engine.session.DeviceSession
import app.devicecloud.engine.session.UnlinkMode
import com.getcapacitor.JSObject
import java.util.concurrent.ConcurrentLinkedQueue
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.sync.Mutex
import okhttp3.mockwebserver.Dispatcher
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okhttp3.mockwebserver.RecordedRequest
import okhttp3.mockwebserver.SocketPolicy
import org.json.JSONObject
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

private const val CODE = "LINKCODE-SECRET"

@RunWith(RobolectricTestRunner::class)
class DeviceBridgeTest {
    private val TEST = Any()
    private val requests = ConcurrentLinkedQueue<Pair<String, String>>()
    private var tokenAnswer: () -> MockResponse = ::tokens
    private var unlinkAnswer: () -> MockResponse = { MockResponse().setBody("{}") }
    private val server = MockWebServer().apply {
        dispatcher = object : Dispatcher() {
            override fun dispatch(request: RecordedRequest): MockResponse {
                val path = request.path.orEmpty()
                requests.add(path to request.body.readUtf8())
                return when (path) {
                    "/connect/token" -> tokenAnswer()
                    "/api/devices/me/unlink" -> unlinkAnswer()
                    else -> MockResponse().setResponseCode(404)
                }
            }
        }
        start()
    }
    private val store = InMemoryEngineStateStore()
    private val vault = InMemoryCredentialStore()
    private val clock = FakeEngineClock()

    /** An address nobody listens on, set as the primary one before the first use of [session]. */
    private var deadPrimary: String? = null
    private val session by lazy {
        val answering = server.url("/").toString()
        DeviceSession(
            ServerAddresses(deadPrimary ?: answering, answering.takeIf { deadPrimary != null }, true),
            AgentIdentity("0.1.0", "arm64-v8a"),
            vault,
            store,
            clock,
        )
    }

    /** The store of the bridge, which cannot write the name of the Device while [nameFails]. */
    private var nameFails = false
    private val bridgeStore = object : EngineStateStore {
        override suspend fun <T> transaction(block: StateTransaction.() -> T): T = store.transaction {
            val before = config(DeviceLinker.DEVICE_NAME)
            val result = block()
            if (nameFails && config(DeviceLinker.DEVICE_NAME) != before) throw IOException("The disk is full")
            result
        }
    }
    private val questions = ConcurrentLinkedQueue<LinkQuestion>()
    private var answer: suspend () -> Boolean = { true }
    private val events = ConcurrentLinkedQueue<String>()
    /** Says when somebody asks for the lock, the only sign from outside that a call waits for it. */
    private class WatchedMutex(private val real: Mutex = Mutex()) : Mutex by real {
        val wanted = CountDownLatch(1)

        override suspend fun lock(owner: Any?) {
            if (owner == null && real.isLocked) wanted.countDown()
            real.lock(owner)
        }
    }

    private val linkLock = WatchedMutex()
    private var configured = true
    private var supported = true
    private var missing = emptyMap<String, List<String>>()
    private val progress = MutableSharedFlow<RunProgress>(extraBufferCapacity = 1, onBufferOverflow = BufferOverflow.DROP_OLDEST)
    private val statusChanges = MutableSharedFlow<Unit>(extraBufferCapacity = 1)
    private val gap = Channel<Unit>()
    private var runControl: RunCommands? = null
    private val plugin by lazy { plugin() }

    private fun plugin(): DeviceCloudBackupPlugin {
        val sessions: suspend () -> ServerSession? = {
            when {
                !configured -> null
                deadPrimary == null -> ServerSession(session, "nas.local")
                else -> ServerSession(session, "nas.local", "nas.example.org")
            }
        }
        val linker = DeviceLinker(
            sessions, bridgeStore, linkLock, ServerUrlCache(),
            { question -> questions.add(question); events.add("asked"); answer() },
            AtomicBoolean(),
            stopWork = { events.add("stop:${requests.count { it.first.endsWith("unlink") }}") },
            startWork = { events.add("start") },
            fallbackName = "Móvil",
        )
        val report = DeviceStatusReport(
            sessions, store, { missing[it].orEmpty() }, FakeDeviceConditions(), { false }, clock,
        )
        return DeviceCloudBackupPlugin().apply {
            shell = ShellHost(
                { supported },
                ShellConfigurator(InMemoryEngineStateStore(), { null }, { true }, { true }, false),
                "0.1.0",
                1L,
                CoroutineScope(Dispatchers.Unconfined),
                linker = linker,
                status = report::read,
                linkScope = CoroutineScope(Dispatchers.Default),
                runControl = runControl,
                runProgress = progress,
                progressGap = { gap.receive() },
                statusChanges = statusChanges,
                // These tests wait for the answer on the main thread.
                afterTheMessage = {},
            )
        }
    }

    @After
    fun stop() = server.shutdown()

    private fun tokens() = MockResponse().setBody(
        JSONObject()
            .put("access_token", "access-secret").put("refresh_token", "refresh-secret")
            .put("expires_in", 3600).put("token_type", "Bearer").put("device_id", "device-1")
            .put("dc_owner_user_name", "lucia").put("dc_owner_display_name", "Lucía")
            .toString(),
    )

    private fun oauthError(error: String) = MockResponse().setResponseCode(400).setBody("""{"error":"$error"}""")

    private fun data(vararg pairs: Pair<String, Any>) = JSObject().apply { pairs.forEach { put(it.first, it.second) } }

    private fun startLink(data: JSObject = data("code" to CODE, "deviceName" to "Galaxy de Lucía")) =
        RecordingCall(data).also(plugin::link)

    private fun link(data: JSObject = data("code" to CODE, "deviceName" to "Galaxy de Lucía")) = startLink(data).await()

    private fun unlink(mode: String? = null) =
        RecordingCall(if (mode == null) JSObject() else data("mode" to mode)).also(plugin::unlink).await()

    private fun status() = RecordingCall().also(plugin::getDeviceStatus).await().resolved!!

    private fun stored() = runBlocking { vault.load() }

    private fun paths() = requests.map { it.first }

    /** Waits for the dialog of the fake and keeps it open. */
    private fun holdTheDialog(): CompletableDeferred<Boolean> {
        val reply = CompletableDeferred<Boolean>()
        answer = { reply.await() }
        return reply
    }

    private fun awaitQuestion() {
        val limit = System.nanoTime() + 20_000_000_000
        while (questions.isEmpty()) {
            check(System.nanoTime() < limit) { "Nothing was asked." }
            Thread.yield()
        }
    }

    @Test
    fun linksAfterTheNativeConfirmationWithTheAccountOfTheServer() {
        val call = link(data("code" to CODE, "deviceName" to "Galaxy de Lucía", "accountName" to "Mallory"))

        assertEquals("device-1" to null, call.resolved?.opt("deviceId") to call.code)
        assertEquals(listOf(LinkQuestion.Link("Galaxy de Lucía", "Lucía (lucia)", "nas.local")), questions.toList())
        assertEquals(true, stored()?.confirmed)
        assertEquals(listOf("asked", "start"), events.toList())
    }

    @Test
    fun ignoresTokensThatThePageSends() {
        val call = link(data("code" to CODE, "deviceName" to "Galaxy", "accessToken" to "stolen", "refreshToken" to "stolen"))

        assertEquals("device-1", call.resolved?.opt("deviceId"))
        assertFalse(requests.any { "stolen" in it.second })
        assertEquals("refresh-secret", stored()?.refreshToken)
    }

    @Test
    fun sendsTheNameItShows() {
        link(data("code" to CODE, "deviceName" to "Galaxy\n\u202Eoculto"))

        assertEquals("Galaxy oculto", (questions.peek() as LinkQuestion.Link).deviceName)
        assertTrue("device_name=Galaxy+oculto" in requests.first().second)
    }

    @Test
    fun theNameThatThePageGivesHasNoQuotes() {
        link(data("code" to CODE, "deviceName" to "a\"b'c \u201cd\u201d \u2018e\u2019 \u300cf\u300d \uff02g\u301f h`\u00b4"))

        assertEquals("abc d e f g h", (questions.peek() as LinkQuestion.Link).deviceName)
    }

    @Test
    fun revokesWhenTheUserRejectsTheAccount() {
        answer = { false }

        val call = link()

        assertEquals("link_rejected" to true, call.code to call.errorData?.opt("revoked"))
        assertEquals(false, call.errorData?.opt("existingDevice"))
        assertTrue("\"revoke\":true" in requests.first { it.first.endsWith("unlink") }.second)
        assertNull(stored())
    }

    @Test
    fun tellsThePageThatARejectedRelinkLeftTheDeviceWaiting() {
        link()
        // What a refused refresh leaves behind.
        runBlocking { store.transaction { putConfig("session.phase", "relink_required") } }
        answer = { false }

        val call = link()

        assertEquals("link_rejected", call.code)
        assertEquals(true to false, call.errorData?.opt("existingDevice") to call.errorData?.opt("revoked"))
        assertTrue("\"revoke\":false" in requests.first { it.first.endsWith("unlink") }.second)
        assertNull(stored())
        assertEquals("relink_required", status().opt("credentialState"))
    }

    private fun relinkOf(deviceId: String) =
        data("code" to CODE, "deviceName" to "Galaxy de Lucía", "relinkDeviceId" to deviceId)

    @Test
    fun aReinstalledAppThatRelinksKeepsTheDeviceWhenTheAccountIsRejected() {
        answer = { false }

        val call = link(relinkOf("device-1"))

        assertEquals(true to false, call.errorData?.opt("existingDevice") to call.errorData?.opt("revoked"))
        assertTrue("\"revoke\":false" in requests.first { it.first.endsWith("unlink") }.second)
        assertEquals("relink_required", status().opt("credentialState"))
        // The page asks again, and this time the account is the right one.
        answer = { true }
        assertEquals("device-1", link(relinkOf("device-1")).resolved?.opt("deviceId"))
        assertEquals("active", status().opt("credentialState"))
    }

    @Test
    fun aCodeOfAnotherDeviceThanTheOneToRelinkIsRevokedWhenRejected() {
        answer = { false }

        val call = link(relinkOf("device-2"))

        assertEquals(false to true, call.errorData?.opt("existingDevice") to call.errorData?.opt("revoked"))
        assertEquals("none", status().opt("credentialState"))
    }

    @Test
    fun saysThatTheDeviceStaysInTheServerWhenItCouldNotBeTold() {
        answer = { false }
        unlinkAnswer = { MockResponse().setSocketPolicy(SocketPolicy.DISCONNECT_AFTER_REQUEST) }

        val call = link()

        assertEquals("link_rejected" to false, call.code to call.errorData?.opt("revoked"))
        assertNull(stored())
    }

    @Test
    fun asksNothingAndRequestsNothingElseWhenTheCredentialCannotBeSaved() {
        vault.failNextSave = true

        val call = link()

        assertEquals("credential_not_persisted", call.code)
        assertEquals(listOf("/connect/token"), paths())
        assertTrue(questions.isEmpty())
        assertEquals("credential_not_persisted", status().opt("credentialState"))
    }

    @Test
    fun aNameThatCannotBeKeptDoesNotStopTheQuestion() {
        nameFails = true

        val call = link()

        assertEquals("device-1" to null, call.resolved?.opt("deviceId") to call.code)
        assertEquals(listOf(LinkQuestion.Link("Galaxy de Lucía", "Lucía (lucia)", "nas.local")), questions.toList())
    }

    @Test
    fun aLinkThatCannotBeSavedAsConfirmedStaysPending() {
        answer = { vault.failNextSave = true; true }

        val call = link()

        assertEquals("credential_not_persisted", call.code)
        assertEquals("link_pending_confirmation", status().opt("credentialState"))
    }

    @Test
    fun theDialogShowsTheServerThatAnswered() {
        deadPrimary = closedAddress()

        // The code travels once: the first try ends at the dead address.
        assertEquals("network", link().code)
        link()

        assertEquals("nas.example.org", (questions.single() as LinkQuestion.Link).host)
    }

    @Test
    fun theDialogShowsBothServersWhileNeitherHasAnswered() {
        deadPrimary = closedAddress()
        runBlocking { vault.save(StoredCredential("refresh", "device-1", emptyList(), Instant.EPOCH, confirmed = true)) }
        answer = { false }

        unlink("local")

        assertEquals("nas.local o nas.example.org", (questions.single() as LinkQuestion.Unlink).host)
    }

    private fun closedAddress() = ServerSocket(0).use { "http://localhost:${it.localPort}/" }

    @Test
    fun passesOnASpentCode() {
        tokenAnswer = { oauthError("invalid_grant") }

        assertEquals("invalid_grant", link().code)
    }

    @Test
    fun saysThatTheOutcomeIsUnknownWhenTheAnswerIsLost() {
        tokenAnswer = { MockResponse().setSocketPolicy(SocketPolicy.DISCONNECT_AFTER_REQUEST) }

        assertEquals("link_outcome_unknown", link().code)
    }

    @Test
    fun isOfNetworkWhenTheServerCannotBeReached() {
        session
        server.shutdown()

        assertEquals("network", link().code)
    }

    @Test
    fun cannotLinkWithoutAServer() {
        configured = false

        assertEquals("not_configured", link().code)
    }

    @Test
    fun aSecondCallWithTheDialogOpenIsCancelled() {
        val reply = holdTheDialog()
        val first = startLink()
        awaitQuestion()

        val second = link()
        val third = unlink()
        reply.complete(true)

        assertEquals(listOf("cancelled_by_user", "cancelled_by_user"), listOf(second.code, third.code))
        assertEquals("device-1", first.await().resolved?.opt("deviceId"))
        assertEquals(1, questions.size)
    }

    @Test
    fun waitsForAConfigurationOfTheServer() {
        runBlocking { linkLock.lock(TEST) }

        val call = startLink()

        assertTrue("link did not wait for the lock", linkLock.wanted.await(5, TimeUnit.SECONDS))
        assertEquals(0 to emptyList<String>(), call.ended to paths())
        linkLock.unlock(TEST)
        assertEquals("device-1", call.await().resolved?.opt("deviceId"))
    }

    @Test
    fun theAccountOfTheServerCannotWriteLinesInTheDialog() {
        tokenAnswer = {
            MockResponse().setBody(
                JSONObject()
                    .put("access_token", "access-secret").put("refresh_token", "refresh-secret")
                    .put("expires_in", 3600).put("token_type", "Bearer").put("device_id", "device-1")
                    .put("dc_owner_user_name", "lucia\u3164").put("dc_owner_display_name", "Lu\u202Ec\n\nServidor: otro")
                    .toString(),
            )
        }

        link()

        assertEquals("Lu c Servidor: otro (lucia)", (questions.peek() as LinkQuestion.Link).account)
    }

    @Test
    fun endsTheCallWhenTheActivityIsDestroyedWithTheDialogOpen() {
        val reply = holdTheDialog()
        val call = startLink()
        awaitQuestion()

        DeviceCloudBackupPlugin::class.java.getDeclaredMethod("handleOnDestroy")
            .apply { isAccessible = true }.invoke(plugin)
        reply.complete(false)

        assertEquals("link_rejected", call.await().code)
        assertNull(stored())
    }

    @Test
    fun asksAgainForALinkThatStayedWithoutConfirmation() = runBlocking {
        session.link(CODE, "Galaxy")
        requests.clear()

        assertEquals("link_pending_confirmation", status().opt("credentialState"))
        val call = link()

        assertEquals("device-1", call.resolved?.opt("deviceId"))
        assertEquals(emptyList<String>(), paths())
        assertEquals(true, stored()?.confirmed)
    }

    @Test
    fun cancellingTheUnlinkChangesNothing() {
        link()
        requests.clear()
        events.clear()
        answer = { false }

        val call = unlink()

        assertEquals("cancelled_by_user", call.code)
        assertEquals(listOf("asked"), events.toList())
        assertEquals(emptyList<String>(), paths())
        assertEquals(true, stored()?.confirmed)
    }

    @Test
    fun stopsTheWorkBeforeTellingTheServer() {
        link()
        events.clear()

        val call = unlink()

        assertNull(call.code)
        assertEquals(listOf("asked", "stop:0"), events.toList())
        assertEquals(LinkQuestion.Unlink(UnlinkMode.Relink, "nas.local"), questions.last())
        assertTrue("\"revoke\":false" in requests.first { it.first.endsWith("unlink") }.second)
        assertNull(stored())
        assertEquals("none", status().opt("credentialState"))
        assertFalse(status().has("deviceName"))
    }

    @Test
    fun aLocalUnlinkDoesNotTouchTheServer() {
        link()
        requests.clear()

        unlink("local")

        assertEquals(emptyList<String>(), paths())
        assertNull(stored())
    }

    @Test
    fun keepsTheLinkAndItsWorkWhenTheServerCannotBeTold() {
        link()
        events.clear()
        unlinkAnswer = { MockResponse().setSocketPolicy(SocketPolicy.DISCONNECT_AFTER_REQUEST) }

        val call = unlink("revoke")

        assertEquals("network", call.code)
        assertEquals("start", events.last())
        assertEquals(true, stored()?.confirmed)
    }

    @Test
    fun cannotRevokeWithADeadCredentialAndSaysSoWithoutAsking() {
        link()
        clock.let { runBlocking { store.transaction { putConfig("session.phase", "relink_required") } } }
        questions.clear()

        val call = unlink("revoke")

        assertEquals("relink_required", call.errorData?.opt("credentialState"))
        assertTrue(questions.isEmpty())
    }

    @Test
    fun rejectsAnUnknownModeOfUnlink() {
        link()
        questions.clear()

        val call = RecordingCall(data("mode" to "erase")).also(plugin::unlink)

        assertTrue(questions.isEmpty())
        assertNull(call.resolved)
    }

    @Test
    fun tellsThePageThatTheStatusChanged() {
        val listener = RecordingCall(data("eventName" to "statusChanged")).also(plugin::addListener)

        link()

        assertTrue(listener.ended > 0)
    }

    @Test
    fun tellsThePageThatTheStatusChangedWhenASliceClosesOrStops() {
        val listener = RecordingCall(data("eventName" to "statusChanged")).also(plugin::addListener)
        plugin.load()

        statusChanges.tryEmit(Unit)

        assertEquals(1, listener.ended)
    }

    @Test
    fun answersTheStatusWithoutTheListenerOfTheBridge() {
        supported = false

        assertEquals("none", status().opt("credentialState"))
        assertEquals("bridge_unsupported", link().code)
        assertEquals("bridge_unsupported", unlink().code)
    }

    @Test
    fun reportsTheStatusWithoutSecrets() {
        link()

        val result = status()

        assertEquals(
            listOf("active", "device-1", "Galaxy de Lucía", "lucia", "Lucía"),
            listOf("credentialState", "deviceId", "deviceName", "ownerUserName", "ownerDisplayName").map { result.opt(it) },
        )
        listOf("access-secret", "refresh-secret", CODE).forEach { assertFalse(it in result.toString()) }
    }

    /** «No cabe: faltan …» (issue 0249): the amount of the `507` goes with its notice. */
    @Test
    fun aQuotaNoticeSaysHowMuchIsMissing() {
        link()
        val now = clock.wallNow()
        runBlocking {
            store.transaction {
                listOf(
                    "quota_exceeded:a" to """{"code":"quota_exceeded","missingBytes":2147483648}""",
                    "quota_exceeded:b" to """{"code":"quota_exceeded"}""",
                    "quota_exceeded:c" to """{"code":"quota_exceeded","missingBytes":0}""",
                ).forEach { (key, json) -> putStatusNote(StatusNote(key, app.devicecloud.engine.platform.Severity.Error, json, now)) }
            }
        }

        val notices = status().getJSONArray("notices")
        val missing = (0 until notices.length()).map { notices.getJSONObject(it) }
            .associate { it.getString("key") to it.opt("missingBytes")?.toString() }

        assertEquals(
            mapOf("quota_exceeded:a" to "2147483648", "quota_exceeded:b" to null, "quota_exceeded:c" to null),
            missing,
        )
    }

    @Test
    fun reportsJobsSourcesPermissionsAndNotices() {
        link()
        missing = mapOf("content://media/external/file" to listOf("media_location"))
        val job = JSONObject(
            """{"id":"job-1","name":"Cámara","revision":1,"enabled":true,"deviceRootNodeId":"n","deleteMode":"keep",
            "schedule":{"kind":"interval","intervalMinutes":60,"cron":null,"timeZone":"UTC","wifiOnly":true,"chargingOnly":false},
            "sources":[{"name":"Galería","clientPath":"content://media/external/file"}],"filters":null,"runRequested":false}""",
        )
        val started = clock.wallNow()
        runBlocking {
            store.transaction {
                replaceJobs(listOf(JobCopy("job-1", 1, true, job.toString(), started)))
                putRun(LocalRun("run-1", "job-1", 1, null, "scheduled", app.devicecloud.engine.platform.RunKind.Normal, RunPhase.Done, "scan", started, started, null, null))
                putStatusNote(StatusNote("clockSkew", app.devicecloud.engine.platform.Severity.Warning, """{"x":"y"}""", started))
            }
        }

        val result = status()

        val reported = result.getJSONArray("jobs").getJSONObject(0)
        assertEquals("job-1" to "Cámara", reported.opt("jobId") to reported.opt("name"))
        assertEquals(started.plusSeconds(3600).toString(), reported.opt("nextRunAt"))
        assertEquals("done", reported.getJSONObject("lastRun").opt("phase"))
        val source = reported.getJSONArray("sources").getJSONObject(0)
        assertEquals("""["media_location"]""", source.getJSONArray("missingPermissions").toString())
        assertFalse(source.has("clientPath"))
        val notice = result.getJSONArray("notices").getJSONObject(0)
        assertEquals("clockSkew" to "warning", notice.opt("key") to notice.opt("severity"))
        assertFalse(notice.has("detail"))
        assertEquals(false, result.opt("notificationsAllowed"))
        assertEquals(false, result.getJSONObject("battery").opt("optimizationExempt"))
    }

    @Test
    fun leavesRunningAndStoppingToTheRuns() {
        val now = RecordingCall().also(plugin::runNow).await()
        val stopCall = RecordingCall().also(plugin::stopRun).await()

        assertEquals(listOf(true, true), listOf(now.notImplemented, stopCall.notImplemented))
    }

    @Test
    fun passesRunNowAndStopToTheirControl() {
        val asked = mutableListOf<String?>()
        runControl = object : RunCommands {
            override suspend fun runNow(jobId: String?) {
                asked.add(jobId)
            }

            override suspend fun stop() {
                asked.add("stop")
            }
        }

        RecordingCall(data("jobId" to "job-1")).also(plugin::runNow).await()
        RecordingCall().also(plugin::stopRun).await()

        assertEquals(listOf("job-1", "stop"), asked)
    }

    @Test
    fun tellsThePageTheProgressOfTheRunAtMostOncePerGap() {
        val listener = RecordingCall(data("eventName" to "runProgress")).also(plugin::addListener)
        plugin.load()
        fun report(files: Long) = progress.tryEmit(RunProgress("job-1", RunPhase.Uploading, files, 9, files * 10, 90))

        report(1)
        val first = listener.resolved?.toString()
        report(2)
        report(3)
        val withinTheGap = listener.ended
        gap.trySend(Unit)

        assertEquals("""{"jobId":"job-1","phase":"uploading","files":1,"bytes":10}""", first)
        assertEquals("events within the gap", 1, withinTheGap)
        assertEquals("""{"jobId":"job-1","phase":"uploading","files":3,"bytes":30}""", listener.resolved?.toString())
    }
}
