package app.devicecloud.engine.schedule

import app.devicecloud.engine.platform.PlanItemKind
import app.devicecloud.engine.platform.LocalRunEntry
import app.devicecloud.engine.platform.ConditionState
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.platform.fakes.FakeDeviceConditions
import app.devicecloud.engine.platform.AccessState
import app.devicecloud.engine.platform.BaselineState
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.RunKind
import app.devicecloud.engine.platform.PendingUserRun
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.RunRequest
import app.devicecloud.engine.platform.RunRequestReason
import app.devicecloud.engine.platform.SourceState
import app.devicecloud.engine.platform.SourceStateKind
import app.devicecloud.engine.platform.fakes.FakeEngineClock
import app.devicecloud.engine.platform.fakes.InMemoryEngineStateStore
import app.devicecloud.engine.platform.fakes.RecordingBackgroundScheduler
import app.devicecloud.engine.protocol.JobsResult
import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.AgentJobSource
import app.devicecloud.engine.protocol.v1.AgentSchedule
import app.devicecloud.engine.protocol.v1.DeleteMode
import app.devicecloud.engine.protocol.v1.DeviceJobsResponse
import app.devicecloud.engine.protocol.v1.ProtocolException
import app.devicecloud.engine.protocol.v1.RunTrigger
import app.devicecloud.engine.protocol.v1.ScheduleKind
import app.devicecloud.engine.session.CredentialNotLoaded
import app.devicecloud.engine.session.RelinkRequired
import app.devicecloud.engine.session.SessionState
import java.io.IOException
import java.time.Duration
import java.time.Instant
import kotlin.time.Duration.Companion.hours
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class SchedulerTest {
    private val clock = FakeEngineClock(Instant.parse("2026-06-01T10:00:00Z"))
    private val store = InMemoryEngineStateStore()
    private val background = RecordingBackgroundScheduler()
    private var served = listOf<AgentJob>()
    private var failure: IOException? = null
    private var etag = "\"1\""
    private var state = SessionState.Active
    private var notLoaded = false
    private var appVersion = "1.0"
    private val asked = mutableListOf<String?>()
    private var serverTime: Instant? = null
    private val conditionsNow = FakeDeviceConditions()

    private fun scheduler() = Scheduler(
        store,
        clock,
        { sent ->
            asked += sent
            failure?.let { throw it }
            if (sent == etag) JobsResult.NotModified(etag)
            else JobsResult.Modified(DeviceJobsResponse("device", serverTime ?: clock.wallNow(), served, null), etag)
        },
        { if (notLoaded) throw CredentialNotLoaded(IOException()) else state },
        background,
        appVersion,
        conditionsNow,
    )

    /** The phone is unlinked, or linked to another account, while the request is in flight. */
    private fun tickWithTheDeviceChanging(after: String?, answer: () -> JobsResult) = runBlocking {
        store.transaction { putConfig("session.device_id", "device") }
        Scheduler(
            store,
            clock,
            {
                runBlocking { store.transaction { putConfig("session.device_id", after) } }
                answer()
            },
            { SessionState.Active },
            background,
            appVersion,
        ).tick()
    }

    @Test
    fun `the answer of a Device that is no longer linked is neither saved nor enqueued`() {
        for (after in listOf(null, "other")) {
            tickWithTheDeviceChanging(after) {
                JobsResult.Modified(DeviceJobsResponse("device", clock.wallNow(), listOf(job(runRequested = true)), null), etag)
            }

            assertEquals(emptyList<String>(), runBlocking { store.transaction { jobs().map { it.jobId } } })
            assertNull(runBlocking { store.transaction { config("scheduler.deviceId") } })
            assertTrue(background.runs.isEmpty())
        }
    }

    @Test
    fun `the refusal of a Device that is no longer linked holds nothing back`() {
        tickWithTheDeviceChanging(null) {
            throw ProtocolException(429, "rate_limited", retryable = true, retryAfter = 1.hours)
        }

        assertNull(runBlocking { store.transaction { config("scheduler.queryHold") } })
    }

    @Test
    fun `the retention runs after every good answer of Jobs, also an unchanged one, and never after a failed one`() {
        fun finishedEntry(run: String) = runBlocking {
            store.transaction {
                putRun(LocalRun(run, "job", 1, null, "schedule", RunKind.Normal, RunPhase.Done, "s", clock.wallNow(), null, null, null))
                putRunEntry(LocalRunEntry(run, 1, "d", "a", PlanItemKind.File, 1, clock.wallNow(), null, null, null, null, null, 0))
            }
        }
        fun entries(run: String) = runBlocking { store.transaction { runEntries(run, null, 10).size } }
        serve(job())

        finishedEntry("first")
        tick()
        assertEquals(0, entries("first"))

        finishedEntry("second")
        tick()
        assertEquals(2, asked.size)
        assertEquals(etag, asked.last())
        assertEquals(0, entries("second"))

        finishedEntry("third")
        failure = IOException("offline")
        tick()
        assertEquals(1, entries("third"))
    }

    @Test
    fun `a retention that cannot be written does not hold the copies back`() {
        val full = object : EngineStateStore {
            override suspend fun <T> transaction(block: StateTransaction.() -> T): T = store.transaction {
                val real = this
                block(object : StateTransaction by real {
                    override fun prune(listedJobIds: Set<String>, now: Instant) = throw IOException("disk full")
                })
            }
        }
        serve(job())
        ranAgo(61)
        val scheduler = Scheduler(
            full,
            clock,
            { JobsResult.Modified(DeviceJobsResponse("device", clock.wallNow(), served, null), etag) },
            { SessionState.Active },
            background,
            appVersion,
            conditionsNow,
        )

        // Every tick, for as long as the disk stays full.
        repeat(2) { assertNull(runCatching { runBlocking { scheduler.tick() } }.exceptionOrNull()) }

        assertEquals(2, background.runs.size)
    }

    private fun tick() = runBlocking { scheduler().tick() }

    private fun due() = runBlocking { scheduler().due() }

    private fun dueIds() = due().map { it.job.id }

    private fun serve(vararg jobs: AgentJob) {
        served = jobs.toList()
        etag += "x"
    }

    private fun job(
        id: String = "job",
        minutes: Int? = 60,
        cron: String? = null,
        zone: String = "Europe/Madrid",
        wifiOnly: Boolean = false,
        chargingOnly: Boolean = false,
        enabled: Boolean = true,
        runRequested: Boolean = false,
        sources: List<AgentJobSource> = emptyList(),
    ) = AgentJob(
        id, id, 1, enabled, "root", DeleteMode.entries.first(),
        AgentSchedule(if (cron != null) ScheduleKind.CRON else ScheduleKind.INTERVAL, minutes.takeIf { cron == null }, cron, zone, wifiOnly, chargingOnly),
        sources, null, runRequested,
    )

    private fun ran(jobId: String, startedAt: Instant, phase: RunPhase = RunPhase.Done, trigger: RunTrigger = RunTrigger.SCHEDULED) = runBlocking {
        store.transaction {
            putRun(
                LocalRun(
                    "$jobId-$startedAt", jobId, 1, null, trigger.wire, RunKind.Normal, phase, "scan", startedAt,
                    startedAt.takeIf { phase.isFinal }, null, null,
                ),
            )
        }
    }

    private fun ranAgo(minutes: Long, jobId: String = "job") = ran(jobId, clock.wallNow() - Duration.ofMinutes(minutes))

    private fun minutes(count: Long) = clock.advance(Duration.ofMinutes(count))

    private fun request(unmetered: Boolean = false, charging: Boolean = false, reason: RunRequestReason = RunRequestReason.Schedule) =
        RunRequest(null, reason, unmetered, charging)

    @Test
    fun aDueWifiOnlyJobIsEnqueuedForAnUnmeteredNetwork() {
        serve(job(wifiOnly = true))
        ranAgo(61)

        assertEquals(TickResult.Done, tick())

        assertEquals(listOf(request(unmetered = true)), background.runs)
    }

    @Test
    fun aJobThatIsNotDueYetIsNotEnqueued() {
        serve(job())
        ranAgo(59)
        tick()
        assertEquals(emptyList<RunRequest>(), background.runs)

        minutes(1)
        tick()
        assertEquals(1, background.runs.size)
    }

    @Test
    fun aNewJobWaitsOneIntervalFromTheMomentItIsKnown() {
        serve(job())
        tick()
        minutes(30)
        // A change of another Job brings the whole list again: the moment the first was known stays.
        serve(job(), job("other", minutes = 600))
        tick()
        minutes(30)

        assertEquals(listOf("job"), dueIds())
    }

    @Test
    fun anIntervalUnderFifteenMinutesIsAppliedAsFifteen() {
        serve(job(minutes = 1))
        ran("job", clock.wallNow())
        tick()
        minutes(14)
        assertEquals(emptyList<String>(), dueIds())

        minutes(1)
        assertEquals(listOf("job"), dueIds())
    }

    @Test
    fun aCronUnderFifteenMinutesIsAppliedAsFifteen() {
        serve(job(cron = "* * * * *"))
        ran("job", clock.wallNow())
        tick()
        minutes(14)
        assertEquals(emptyList<String>(), dueIds())

        minutes(1)
        assertEquals(listOf("job"), dueIds())
    }

    @Test
    fun aDailyCronIsDueOnceAtTheLocalHourAcrossTheAutumnChange() {
        clock.setWall(Instant.parse("2026-10-24T01:00:00Z"))
        serve(job(cron = "0 3 * * *"))
        ran("job", clock.wallNow())
        tick()
        clock.setWall(Instant.parse("2026-10-25T01:59:00Z"))
        assertEquals(emptyList<String>(), dueIds())

        clock.setWall(Instant.parse("2026-10-25T02:00:00Z"))
        assertEquals(listOf(Instant.parse("2026-10-25T02:00:00Z")), due().map { it.dueAt })
        ran("job", clock.wallNow())
        minutes(60)
        assertEquals(emptyList<String>(), dueIds())
    }

    @Test
    fun firingsMissedWhileTheDeviceWasOffAreRecoveredOnce() {
        serve(job(cron = "0 3 * * *"))
        ran("job", Instant.parse("2026-05-29T01:00:00Z"))
        tick()

        assertEquals(1, background.runs.size)
        assertEquals(listOf(Instant.parse("2026-05-30T01:00:00Z")), due().map { it.dueAt })
        ran("job", clock.wallNow())
        assertEquals(emptyList<String>(), dueIds())
    }

    @Test
    fun aClockSetBackNeitherBlocksTheJobNorFiresItInALoop() {
        serve(job())
        ran("job", clock.wallNow())
        tick()
        clock.setWall(clock.wallNow() - Duration.ofDays(30))
        assertEquals(emptyList<String>(), dueIds())

        minutes(60)
        assertEquals(listOf("job"), dueIds())
        ran("job", clock.wallNow())
        minutes(15)
        assertEquals(emptyList<String>(), dueIds())
        minutes(45)
        assertEquals(listOf("job"), dueIds())
    }

    @Test
    fun aClockSetForwardFiresOneRun() {
        serve(job())
        ran("job", clock.wallNow())
        tick()
        clock.setWall(clock.wallNow() + Duration.ofDays(30))

        assertEquals(listOf("job"), dueIds())
        ran("job", clock.wallNow())
        assertEquals(emptyList<String>(), dueIds())
    }

    @Test
    fun aRunRequestedSkipsTheConditions() {
        serve(job(chargingOnly = true, wifiOnly = true, runRequested = true))

        tick()

        assertEquals(listOf(request(reason = RunRequestReason.RunRequested)), background.runs)
        assertEquals(listOf(RunTrigger.MANUAL), due().map { it.trigger })
    }

    @Test
    fun theWorkTakesTheLeastDemandingConditionsOfTheDueJobs() {
        serve(job("a", wifiOnly = true, chargingOnly = true), job("b", wifiOnly = true))
        ranAgo(61, "a")
        ranAgo(61, "b")

        tick()

        assertEquals(listOf(request(unmetered = true)), background.runs)
    }

    private fun twoJobsWithDifferentConditions() {
        serve(job("wifi", wifiOnly = true), job("charging", chargingOnly = true))
        ranAgo(61, "wifi")
        ranAgo(61, "charging")
    }

    @Test
    fun incompatibleConditionsNeverLeaveTheWorkWithoutThem() {
        twoJobsWithDifferentConditions()

        tick()

        assertEquals(listOf(request(unmetered = true)), background.runs)
    }

    @Test
    fun theWorkTakesTheConditionsOfTheDueJobThatCanRunNow() {
        twoJobsWithDifferentConditions()
        conditionsNow.network = ConditionState.NotMet

        tick()

        assertEquals(listOf(request(charging = true)), background.runs)
    }

    @Test
    fun aDueJobCarriesItsConditionsUnlessTheyAreSkipped() {
        serve(job("a", wifiOnly = true, chargingOnly = true), job("b", wifiOnly = true, runRequested = true))
        ranAgo(61, "a")
        tick()

        assertEquals(
            mapOf("a" to RunConditions(unmeteredNetwork = true, charging = true), "b" to RunConditions.NONE),
            due().associate { it.job.id to it.conditions },
        )
    }

    @Test
    fun aConditionIsOnlyUnmetWhenItIsKnownToBe() {
        val both = RunConditions(unmeteredNetwork = true, charging = true)
        fun metWith(network: ConditionState, power: ConditionState) =
            both.metBy(FakeDeviceConditions().also { it.network = network; it.power = power })

        assertEquals(
            listOf(true, false, false),
            listOf(
                metWith(ConditionState.Unknown, ConditionState.Unknown),
                metWith(ConditionState.NotMet, ConditionState.Met),
                metWith(ConditionState.Met, ConditionState.NotMet),
            ),
        )
    }

    @Test
    fun aDisabledJobIsNotEnqueued() {
        serve(job(enabled = false, runRequested = true))
        ranAgo(600)
        tick()

        assertEquals(emptyList<RunRequest>(), background.runs)
        assertEquals(1, asked.size)
    }

    @Test
    fun aPautaThatCannotBeEvaluatedDoesNotStopTheOtherJobs() {
        serve(job("zone", cron = "0 3 * * *", zone = "Mars/Olympus"), job("cron", cron = "0 0 31 2 *"), job("none", minutes = null), job("good"))
        listOf("zone", "cron", "none", "good").forEach { ranAgo(2000, it) }
        tick()

        assertEquals(listOf("good"), dueIds())
        assertEquals(1, background.runs.size)
    }

    @Test
    fun anUnfinishedRunIsDueAtOnceWithItsTrigger() {
        serve(job(chargingOnly = true))
        ran("job", clock.wallNow(), RunPhase.Uploading, RunTrigger.MANUAL)
        tick()

        assertEquals(listOf(RunTrigger.MANUAL), due().map { it.trigger })
        assertEquals("job-${clock.wallNow()}", due().single().resume?.id)
        assertEquals(listOf(request(reason = RunRequestReason.RunRequested)), background.runs)
    }

    private fun stoppedRun(): String {
        serve(job(chargingOnly = true))
        ran("job", clock.wallNow(), RunPhase.Uploading, RunTrigger.MANUAL)
        tick()
        background.runs.clear()
        runBlocking { store.holdStoppedRuns(clock) }
        return "job-${clock.wallNow()}"
    }

    @Test
    fun aRunStoppedByTheUserGoesOnAtTheNextPautaWithTheConditionsOfItsJob() {
        val run = stoppedRun()
        minutes(15)
        tick()
        assertEquals(emptyList<RunRequest>() to emptyList<String>(), background.runs to dueIds())

        minutes(45)
        tick()

        assertEquals(listOf(request(charging = true)), background.runs)
        assertEquals(listOf(RunTrigger.SCHEDULED to run), due().map { it.trigger to it.resume?.id })
    }

    @Test
    fun copyNowOrARunRequestedGoesOnWithAStoppedRunAtOnce() {
        val run = stoppedRun()
        runBlocking { store.releaseStoppedRun("job") }
        assertEquals(listOf(run), due().map { it.resume?.id })

        runBlocking { store.holdStoppedRuns(clock) }
        serve(job(runRequested = true))
        tick()

        assertEquals(listOf(RunTrigger.MANUAL to run), due().map { it.trigger to it.resume?.id })
    }

    @Test
    fun aStopIsSpentOnceTheServerTakesTheRunAgainSoThatItsContinuationIsDue() {
        val run = stoppedRun()
        serve(job(chargingOnly = true, runRequested = true))
        tick()

        runBlocking { scheduler().runOpened("job") }

        // The next slice of the same run: nothing was asked for again, and nothing holds it.
        assertEquals(listOf(run), due().map { it.resume?.id })
    }

    @Test
    fun forgettingTheScheduleForgetsTheStop() {
        stoppedRun()

        runBlocking { store.transaction { with(Scheduler) { forgetSchedule() } } }

        assertNull(runBlocking { store.transaction { config("scheduler.stoppedAt:job") } })
    }

    @Test
    fun aSourceNotVerifiedForAWeekIsDueAsAFullVerification() {
        serve(job(minutes = 100_000, sources = listOf(AgentJobSource("Camera", "media:images", null))))
        ran("job", clock.wallNow())
        runBlocking {
            store.transaction {
                putSourceState(
                    SourceState(
                        "job", 0, "Camera", "media:images", SourceStateKind.MediaStore, "root", null, BaselineState.Established,
                        AccessState.Ok, clock.wallNow(), true, clock.wallNow(), false, null, 1,
                    ),
                )
            }
        }
        tick()
        clock.advance(Duration.ofDays(7) - Duration.ofMinutes(1))
        assertEquals(emptyList<String>(), dueIds())

        minutes(1)
        assertEquals(listOf(RunKind.FullVerify), due().map { it.kind })
    }

    private fun refreshedSources(): List<Set<String>> = runBlocking {
        val answers = mutableListOf<Set<String>>()
        scheduler().refresh { answers += it }
        answers
    }

    @Test
    fun aGoodAnswerSaysWhichSourcePathsAreInUse() {
        serve(
            job("one", sources = listOf(AgentJobSource("a", "content://a", null))),
            job("two", enabled = false, sources = listOf(AgentJobSource("b", "/storage/b", null))),
        )
        val inUse = setOf("content://a", "/storage/b")

        // The list and, the second time, the copy confirmed with the ETag.
        assertEquals(listOf(inUse) to listOf(inUse), refreshedSources() to refreshedSources())
    }

    @Test
    fun withoutAGoodAnswerNothingIsSaidAboutTheSources() {
        failure = IOException()
        assertEquals(emptyList<Set<String>>(), refreshedSources())
        failure = ProtocolException(500, "server_error", retryable = true)
        assertEquals(emptyList<Set<String>>(), refreshedSources())
        failure = RelinkRequired()
        assertEquals(emptyList<Set<String>>(), refreshedSources())
        failure = null
        state = SessionState.RelinkRequired
        assertEquals(emptyList<Set<String>>(), refreshedSources())
        state = SessionState.None
        assertEquals(emptyList<Set<String>>(), refreshedSources())
    }

    @Test
    fun aCopyThatCannotBeReadSaysNothingAboutTheSources() {
        serve(job("one"))
        tick()
        runBlocking {
            store.transaction { replaceJobs(jobs().map { it.copy(json = "{}") }) }
        }

        assertEquals(emptyList<Set<String>>(), refreshedSources())
    }

    @Test
    fun theListIsAskedWithTheEtagOfTheCopy() {
        serve(job())
        tick()
        tick()
        assertEquals(listOf(null, etag), asked)

        // The data of the backup was removed (a new link): the old ETag must not answer for an empty copy.
        runBlocking { store.transaction { deleteBackupData() } }
        tick()

        assertNull(asked.last())
        assertEquals(listOf("job"), runBlocking { store.transaction { jobs().map { it.jobId } } })
    }

    @Test
    fun withoutTheServerNothingIsEnqueuedAndTheTickIsRetried() {
        serve(job())
        ranAgo(61)
        tick()
        background.runs.clear()
        failure = IOException("unreachable")

        assertEquals(TickResult.Retry, tick())

        assertEquals(emptyList<RunRequest>(), background.runs)
        assertEquals(listOf("job"), dueIds())
    }

    @Test
    fun aDeviceThatHasToBeLinkedAgainAsksAndEnqueuesNothing() {
        serve(job())
        ranAgo(61)
        tick()
        background.runs.clear()
        asked.clear()

        listOf(SessionState.RelinkRequired, SessionState.None, SessionState.LinkPendingConfirmation)
            .forEach {
                state = it
                assertEquals(TickResult.Done, tick())
            }

        assertEquals(emptyList<String?>(), asked)
        assertEquals(emptyList<RunRequest>(), background.runs)
    }

    @Test
    fun aRevocationLearntByTheQueryEnqueuesNothing() {
        serve(job())
        ranAgo(61)
        tick()
        background.runs.clear()
        failure = RelinkRequired()

        assertEquals(TickResult.Done, tick())

        assertEquals(2, asked.size)
        assertEquals(emptyList<RunRequest>(), background.runs)
    }

    @Test
    fun aCredentialThatCannotBeReadJustNowIsRetried() {
        notLoaded = true

        assertEquals(TickResult.Retry, tick())
        assertEquals(emptyList<String?>(), asked)
    }

    @Test
    fun aServerThatNoLongerAcceptsTheAppIsAskedOnceOnEachTick() {
        serve(job())
        ranAgo(61)
        tick()
        background.runs.clear()
        asked.clear()
        failure = ProtocolException(426, "protocol_unsupported")
        tick()
        state = SessionState.ProtocolUnsupported
        minutes(15)
        assertEquals(TickResult.Done, tick())
        assertEquals(2, asked.size)
        minutes(15)
        tick()
        assertEquals(3, asked.size)
        assertEquals(emptyList<RunRequest>(), background.runs)

        // The server takes this app again: the next tick runs what is due, without a restart or an update.
        failure = null
        minutes(15)
        tick()

        assertEquals(4, asked.size)
        assertEquals(1, background.runs.size)
        assertEquals(false, runBlocking { store.transaction { statusNotes().any { it.key == "protocolUnsupported" } } })
    }

    @Test
    fun aRetryAfterOfTheQueryIsRespectedByTheNextTicks() {
        serve(job())
        failure = ProtocolException(429, "rate_limited", retryable = true, retryAfter = 1.hours)
        tick()
        minutes(30)
        tick()
        assertEquals(1, asked.size)

        minutes(30)
        tick()
        assertEquals(2, asked.size)
    }

    @Test
    fun aDeferredDeviceEnqueuesNothingUntilItsTimeHasPassed() {
        serve(job(), job("requested", runRequested = true))
        ranAgo(61)
        runBlocking { scheduler().defer(2.hours) }
        tick()
        assertEquals(emptyList<RunRequest>(), background.runs)

        // Setting the clock does not shorten nor lengthen the wait.
        clock.setWall(clock.wallNow() - Duration.ofDays(1))
        minutes(119)
        tick()
        assertEquals(emptyList<RunRequest>(), background.runs)
        minutes(1)
        tick()
        assertEquals(1, background.runs.size)
    }

    @Test
    fun aDeferralWithoutATimeIsNotRetriedOnEveryTick() {
        serve(job())
        ranAgo(61)
        runBlocking { scheduler().defer(null) }
        minutes(15)
        tick()
        assertEquals(emptyList<RunRequest>(), background.runs)

        minutes(45)
        tick()
        assertEquals(1, background.runs.size)
    }

    @Test
    fun aDeferralSurvivesARebootByTheWallClock() {
        serve(job())
        ranAgo(61)
        clock.advance(Duration.ofDays(5))
        tick()
        background.runs.clear()
        runBlocking { scheduler().defer(2.hours) }
        // Rebooted: the monotonic clock starts again.
        val later = clock.wallNow() + Duration.ofHours(3)
        val rebooted = FakeEngineClock(later)
        val after = Scheduler(store, rebooted, { JobsResult.NotModified(etag) }, { state }, background, appVersion)

        runBlocking { after.tick() }

        assertEquals(1, background.runs.size)
    }

    @Test
    fun anAcceptedRunSpendsTheRequest() {
        serve(job(runRequested = true))
        tick()
        assertEquals(listOf("job"), dueIds())
        runBlocking { scheduler().runOpened("job") }

        assertEquals(emptyList<String>(), dueIds())
        tick()
        assertNull(asked.last())
    }

    @Test
    fun aClockFarFromTheServerLeavesANotice() {
        serve(job())
        serverTime = clock.wallNow() + Duration.ofMinutes(6)
        tick()

        assertEquals(listOf("clockSkew"), runBlocking { store.transaction { statusNotes().map { it.key } } })
    }

    @Test
    fun `a copy now that is still pending is enqueued by the tick, without conditions, until it is done`() {
        serve(job(wifiOnly = true))
        ranAgo(1)
        runBlocking { store.transaction { putPendingUserRun(PendingUserRun("job", clock.wallNow())) } }

        tick()
        assertEquals(listOf(request(reason = RunRequestReason.RunRequested)), background.runs)

        runBlocking { store.transaction { deletePendingUserRun("job") } }
        tick()
        assertEquals(1, background.runs.size)
    }
}
