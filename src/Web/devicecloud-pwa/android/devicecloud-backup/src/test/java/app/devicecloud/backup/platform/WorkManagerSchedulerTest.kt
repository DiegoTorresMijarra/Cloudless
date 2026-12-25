package app.devicecloud.backup.platform

import android.app.Service
import android.app.job.JobService
import android.content.Context
import android.net.NetworkCapabilities
import androidx.test.core.app.ApplicationProvider
import androidx.work.BackoffPolicy
import androidx.work.Configuration
import androidx.work.Constraints
import androidx.work.WorkInfo
import androidx.work.WorkManager
import androidx.work.Worker
import androidx.work.WorkerParameters
import app.devicecloud.engine.platform.RunRequest
import app.devicecloud.engine.platform.RunRequestReason
import java.time.Duration
import org.junit.Assert.assertEquals
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

class IdleWorker(context: Context, parameters: WorkerParameters) : Worker(context, parameters) {
    override fun doWork(): Result = Result.success()
}

/** Without `work-testing` here: outside the default process nothing runs in-process, so the works stay enqueued. */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [29, 36])
class WorkManagerSchedulerTest {
    private lateinit var workManager: WorkManager
    private lateinit var scheduler: WorkManagerScheduler

    @Before
    fun start() {
        val context = ApplicationProvider.getApplicationContext<Context>()
        try {
            WorkManager.initialize(context, Configuration.Builder().setDefaultProcessName("another.process").build())
        } catch (_: IllegalStateException) {
            // Initialized by a previous test of the same classloader.
        }
        workManager = WorkManager.getInstance(context)
        workManager.cancelAllWork().result.get()
        workManager.pruneWork().result.get()
        scheduler = WorkManagerScheduler(
            workManager,
            IdleWorker::class.java,
            IdleWorker::class.java,
            CopyNowStarter(context, JobService::class.java, Service::class.java),
        )
    }

    private fun works(name: String): List<WorkInfo> = workManager.getWorkInfosForUniqueWork(name).get()

    private fun request(unmetered: Boolean = false, charging: Boolean = false, delay: Duration = Duration.ZERO) =
        RunRequest(null, RunRequestReason.Schedule, unmetered, charging, delay)

    /**
     * What a work asks of its network (§7.2), out of the capabilities that would stop a Wi-Fi without
     * internet or a VPN and the one of "Wi-Fi only".
     */
    private fun network(constraints: Constraints): List<Int>? = constraints.requiredNetworkRequest?.let { request ->
        listOf(
            NetworkCapabilities.NET_CAPABILITY_INTERNET,
            NetworkCapabilities.NET_CAPABILITY_VALIDATED,
            NetworkCapabilities.NET_CAPABILITY_NOT_VPN,
            NetworkCapabilities.NET_CAPABILITY_NOT_METERED,
        ).filter(request::hasCapability)
    }

    private val anyNetwork = emptyList<Int>()
    private val unmeteredNetwork = listOf(NetworkCapabilities.NET_CAPABILITY_NOT_METERED)

    private fun conditions() = works(WorkManagerScheduler.RUN)
        .map { Triple(it.state, network(it.constraints), it.constraints.requiresCharging()) }

    @Test
    fun theTickIsOneUniquePeriodicWorkWithAnyNetworkEvenWithoutInternet() {
        scheduler.ensurePeriodicTick(15)
        val first = works(WorkManagerScheduler.TICK).map { it.id }
        scheduler.ensurePeriodicTick(15)
        val tick = works(WorkManagerScheduler.TICK)

        assertEquals(1, tick.size)
        assertEquals(first, tick.map { it.id })
        assertEquals(
            listOf<Any?>(Duration.ofMinutes(15).toMillis(), anyNetwork, false),
            tick.single().let {
                listOf(it.periodicityInfo?.repeatIntervalMillis, network(it.constraints), it.constraints.requiresCharging())
            },
        )
    }

    @Test
    fun aCancelledTickIsScheduledAgain() {
        scheduler.ensurePeriodicTick(15)
        workManager.cancelAllWork().result.get()

        scheduler.ensurePeriodicTick(15)

        assertEquals(1, works(WorkManagerScheduler.TICK).count { it.state == WorkInfo.State.ENQUEUED })
    }

    @Test
    fun bothWorksBackOffExponentiallyFromThirtySeconds() {
        val specs = listOf(scheduler.tickRequest(15).workSpec, scheduler.runRequest(request()).workSpec)

        assertEquals(
            List(2) { BackoffPolicy.EXPONENTIAL to 30_000L },
            specs.map { it.backoffPolicy to it.backoffDelayDuration },
        )
    }

    @Test
    fun aWifiOnlyRunWaitsForAnUnmeteredNetwork() {
        scheduler.enqueueRun(request(unmetered = true))

        assertEquals(listOf(Triple(WorkInfo.State.ENQUEUED, unmeteredNetwork, false)), conditions())
    }

    @Test
    fun aChargingOnlyRunWaitsForPowerAndAnyNetwork() {
        scheduler.enqueueRun(request(charging = true))

        assertEquals(listOf(Triple(WorkInfo.State.ENQUEUED, anyNetwork, true)), conditions())
    }

    @Test
    fun aSecondRunDoesNotDuplicateTheOneAlreadyEnqueued() {
        scheduler.enqueueRun(request())
        val first = works(WorkManagerScheduler.RUN).map { it.id }
        scheduler.enqueueRun(request())

        assertEquals(1, first.size)
        assertEquals(first, works(WorkManagerScheduler.RUN).map { it.id })
    }

    @Test
    fun theEnqueuedRunTakesTheConditionsOfTheLastRequest() {
        scheduler.enqueueRun(request(unmetered = true, charging = true))
        val first = works(WorkManagerScheduler.RUN).map { it.id }

        // A Job with softer conditions became due: it does not wait for the other one's.
        scheduler.enqueueRun(request())

        assertEquals(1, first.size)
        assertEquals(first, works(WorkManagerScheduler.RUN).map { it.id })
        assertEquals(listOf(Triple(WorkInfo.State.ENQUEUED, anyNetwork, false)), conditions())

        // And the other way round, when the user makes the Job stricter.
        scheduler.enqueueRun(request(unmetered = true))

        assertEquals(listOf(Triple(WorkInfo.State.ENQUEUED, unmeteredNetwork, false)), conditions())
    }

    @Test
    fun aRetryAfterIsTheInitialDelayOfTheRun() {
        scheduler.enqueueRun(request(delay = Duration.ofMinutes(20)))

        assertEquals(listOf(Duration.ofMinutes(20).toMillis()), works(WorkManagerScheduler.RUN).map { it.initialDelayMillis })
    }

    @Test
    fun aContinuationIsAppendedBehindTheSliceInProgress() {
        scheduler.enqueueRun(request(unmetered = true))

        scheduler.enqueueRun(RunRequest(null, RunRequestReason.Continuation, true, false))

        assertEquals(
            listOf(WorkInfo.State.BLOCKED, WorkInfo.State.ENQUEUED),
            conditions().map { it.first }.sortedBy { it.name },
        )
    }
}
