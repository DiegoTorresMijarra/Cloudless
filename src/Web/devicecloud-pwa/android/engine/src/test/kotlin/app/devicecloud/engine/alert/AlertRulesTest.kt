package app.devicecloud.engine.alert

import app.devicecloud.engine.platform.AlertKind
import app.devicecloud.engine.platform.AlertState
import app.devicecloud.engine.platform.EngineAlert
import app.devicecloud.engine.platform.JobCopy
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.Notifier
import app.devicecloud.engine.platform.RunKind
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.Severity
import app.devicecloud.engine.platform.StatusNote
import app.devicecloud.engine.platform.fakes.FakeEngineClock
import app.devicecloud.engine.platform.fakes.InMemoryEngineStateStore
import app.devicecloud.engine.session.SessionState
import java.time.Duration
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Before
import org.junit.Test

/** The rules of app-android.md §10: what alerts, how often and until when. */
class AlertRulesTest {
    private val store = InMemoryEngineStateStore()
    private val clock = FakeEngineClock()
    private val shown = mutableListOf<EngineAlert>()
    private val cleared = mutableListOf<Pair<AlertKind, String>>()
    private var session: SessionState? = SessionState.Active
    private val notifier = object : Notifier {
        override fun alert(alert: EngineAlert) {
            shown += alert
        }

        override fun clear(kind: AlertKind, key: String) {
            cleared += kind to key
        }
    }
    private var runs = 0

    @Before
    fun jobs() = state {
        replaceJobs(listOf(copy("photos", "Fotos"), copy("docs", "Documentos")))
    }

    @Test
    fun aRunThatFailsForTheQuotaAlertsWithItsReport() {
        run("photos", RunPhase.Failed, "quota_exceeded")

        evaluate()

        assertEquals(
            listOf(EngineAlert(AlertKind.RunFailed, "photos", jobId = "photos", runId = "server-1", jobName = "Fotos")),
            shown,
        )
    }

    @Test
    fun aJobStuckSliceAfterSliceAlertsFromTheThirdOnOncePerDay() {
        state { putConfig("job.failures:photos", "2") }
        evaluate()
        assertEquals(emptyList<EngineAlert>(), shown)

        state { putConfig("job.failures:photos", "3") }
        evaluate()
        evaluate()
        assertEquals(listOf(EngineAlert(AlertKind.RunFailed, "photos", jobId = "photos", jobName = "Fotos")), shown)

        clock.advance(Duration.ofHours(25))
        evaluate()
        assertEquals(2, shown.size)
    }

    @Test
    fun aJobIsAlertedAtMostOncePerDay() {
        run("photos", RunPhase.Failed, "quota_exceeded")
        evaluate()

        clock.advance(Duration.ofHours(3))
        run("photos", RunPhase.Failed, "IOException")
        run("docs", RunPhase.Failed, "IOException")
        evaluate()
        assertEquals(listOf("photos", "docs"), shown.map { it.key })

        // The one kept quiet does not come out later; a new failure does.
        clock.advance(Duration.ofHours(22))
        evaluate()
        assertEquals(2, shown.size)

        run("photos", RunPhase.Failed, "IOException")
        evaluate()
        assertEquals(listOf("photos", "docs", "photos"), shown.map { it.key })
    }

    @Test
    fun aRunStoppedByTheUserOrTheSystemIsNotAFailure() {
        listOf("user_stopped", "inactive", "superseded", "plan_outdated", "device_relink_required").forEach {
            run("photos", RunPhase.Failed, it)
            evaluate()
        }
        run("photos", RunPhase.Cancelled, "user_stopped")
        run("docs", RunPhase.Uploading)
        evaluate()

        assertEquals(emptyList<EngineAlert>(), shown)

        run("docs", RunPhase.Failed, "IOException")
        evaluate()
        assertEquals(listOf("docs"), shown.map { it.key })
    }

    @Test
    fun aCompletedRunWithAFileOverTheQuotaAlerts() {
        run("photos", RunPhase.Done, stats = """{"report":{"issues":[{"code":"file_locked"}]}}""")
        evaluate()
        assertEquals(emptyList<EngineAlert>(), shown)

        run("photos", RunPhase.Done, stats = """{"report":{"issues":[{"code":"quota_exceeded"}]}}""")
        evaluate()

        assertEquals(listOf("server-2"), shown.map { it.runId })
    }

    @Test
    fun aLaterSuccessTakesTheAlertBack() {
        run("photos", RunPhase.Failed, "IOException")
        evaluate()
        evaluate()
        assertEquals(emptyList<Pair<AlertKind, String>>(), cleared)

        // Stopping a run says nothing of the failure.
        run("photos", RunPhase.Cancelled, "user_stopped")
        evaluate()
        assertEquals(emptyList<Pair<AlertKind, String>>(), cleared)

        run("photos", RunPhase.Done)
        evaluate()

        assertEquals(listOf(AlertKind.RunFailed to "photos"), cleared)
        // It still counts for the one per day.
        run("photos", RunPhase.Failed, "IOException")
        evaluate()
        assertEquals(1, shown.size)
    }

    @Test
    fun anotherProcessDoesNotRepeatAnAlert() {
        run("photos", RunPhase.Failed, "IOException")
        session = SessionState.RelinkRequired
        evaluate()
        clock.advance(Duration.ofDays(3))

        evaluate()

        assertEquals(listOf(AlertKind.RunFailed, AlertKind.RelinkRequired), shown.map { it.kind }.sortedBy { it.ordinal })
        assertEquals(emptyList<Pair<AlertKind, String>>(), cleared)
    }

    @Test
    fun deletionsWaitingAreAlertedOncePerRunWithTheirCount() {
        val first = run("photos", RunPhase.Uploading, stats = """{"pendingDeletions":150}""")
        evaluate()
        evaluate()

        assertEquals(
            listOf(
                EngineAlert(
                    AlertKind.MassDeletionPending, first, jobId = "photos", runId = "server-1", jobName = "Fotos",
                    count = 150,
                ),
            ),
            shown,
        )

        // One that has not closed its plan says nothing of them.
        run("photos", RunPhase.Scanning)
        evaluate()
        assertEquals(emptyList<Pair<AlertKind, String>>(), cleared)

        val next = run("photos", RunPhase.Done, stats = """{"pendingDeletions":151}""")
        evaluate()
        assertEquals(listOf(first, next), shown.map { it.key })
        assertEquals(listOf(AlertKind.MassDeletionPending to first), cleared)

        run("photos", RunPhase.Done, stats = """{"pendingDeletions":0}""")
        evaluate()
        assertEquals(listOf(AlertKind.MassDeletionPending to first, AlertKind.MassDeletionPending to next), cleared)
        assertEquals(2, shown.size)
    }

    @Test
    fun relinkIsAlertedUntilItIsResolved() {
        session = SessionState.RelinkRequired
        evaluate()
        evaluate()
        session = SessionState.LinkPendingConfirmation
        evaluate()
        assertEquals(listOf(AlertKind.RelinkRequired), shown.map { it.kind })
        assertEquals(emptyList<Pair<AlertKind, String>>(), cleared)

        session = SessionState.Active
        evaluate()
        assertEquals(listOf(AlertKind.RelinkRequired), cleared.map { it.first })

        session = SessionState.RelinkRequired
        evaluate()
        assertEquals(2, shown.size)
    }

    @Test
    fun theRefusedProtocolIsAlertedOncePerVersion() {
        state { putStatusNote(StatusNote("protocolUnsupported", Severity.Error, "{}", clock.wallNow())) }
        evaluate()
        evaluate()

        assertEquals(listOf(EngineAlert(AlertKind.ProtocolUnsupported, "1.0.0")), shown)

        state { deleteStatusNote("protocolUnsupported") }
        evaluate()
        assertEquals(listOf(AlertKind.ProtocolUnsupported to "1.0.0"), cleared)
    }

    @Test
    fun theAlertTheUpdateCheckShowedIsNotRepeatedAndIsTakenBack() {
        state {
            putStatusNote(StatusNote("protocolUnsupported", Severity.Error, "{}", clock.wallNow()))
            putAlertState(AlertState(AlertKind.ProtocolUnsupported, "1.0.0", clock.wallNow()))
        }
        evaluate()
        state { deleteStatusNote("protocolUnsupported") }
        evaluate()

        assertEquals(emptyList<EngineAlert>(), shown)
        assertEquals(listOf(AlertKind.ProtocolUnsupported to "1.0.0"), cleared)
    }

    @Test
    fun whatTheStoreNoLongerHoldsIsTakenBack() {
        run("photos", RunPhase.Failed, "IOException")
        val pending = run("docs", RunPhase.Done, stats = """{"pendingDeletions":3}""")
        evaluate()

        // Unlinked, or linked to another account.
        state { deleteBackupData() }
        session = SessionState.None
        evaluate()
        evaluate()

        assertEquals(
            listOf(AlertKind.RunFailed to "photos", AlertKind.MassDeletionPending to pending),
            cleared.sortedBy { it.first.ordinal },
        )
    }

    private fun evaluate() = runBlocking {
        AlertRules(store, clock, notifier, "1.0.0") { session }.evaluate()
    }

    private fun <T> state(block: app.devicecloud.engine.platform.StateTransaction.() -> T): T =
        runBlocking { store.transaction(block) }

    private fun copy(id: String, name: String) =
        JobCopy(id, 1, true, """{"id":"$id","name":"$name"}""", clock.wallNow())

    /** A run that starts after the ones before; returns its id. */
    private fun run(jobId: String, phase: RunPhase, reason: String? = null, stats: String? = null): String {
        clock.advance(Duration.ofSeconds(1))
        val number = ++runs
        val id = "local-$number"
        val now = clock.wallNow()
        state {
            putRun(
                LocalRun(
                    id = id,
                    jobId = jobId,
                    jobRevision = 1,
                    serverRunId = "server-$number",
                    trigger = "scheduled",
                    kind = RunKind.Normal,
                    phase = phase,
                    scanId = "scan-$number",
                    startedAt = now,
                    finishedAt = now.takeIf { phase.isFinal },
                    endReason = reason,
                    statsJson = stats,
                ),
            )
        }
        return id
    }
}
