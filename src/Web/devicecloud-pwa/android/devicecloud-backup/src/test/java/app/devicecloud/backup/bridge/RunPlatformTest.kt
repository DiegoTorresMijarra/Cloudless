package app.devicecloud.backup.bridge

import java.util.concurrent.CountDownLatch
import org.robolectric.shadows.ShadowService
import org.robolectric.annotation.Implements
import org.robolectric.annotation.Implementation
import android.app.Service
import android.app.NotificationManager
import android.content.ComponentName
import kotlinx.coroutines.yield
import kotlinx.coroutines.launch
import kotlinx.coroutines.Dispatchers
import app.devicecloud.engine.platform.PendingUserRun
import app.devicecloud.engine.platform.JobCopy
import android.os.Build
import java.time.Instant
import app.devicecloud.engine.platform.RunKind
import app.devicecloud.engine.platform.LocalRun
import org.robolectric.shadows.ShadowPowerManager
import org.robolectric.shadows.ShadowSystemClock
import org.robolectric.util.ReflectionHelpers
import kotlin.time.Duration.Companion.milliseconds
import android.os.PersistableBundle
import android.app.Application
import android.app.Notification
import android.app.job.JobParameters
import android.app.job.JobScheduler
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.NetworkCapabilities
import android.os.Looper
import android.os.PowerManager
import androidx.test.core.app.ApplicationProvider
import androidx.work.Configuration
import androidx.work.ForegroundInfo
import androidx.work.ForegroundUpdater
import androidx.work.ListenableWorker
import androidx.work.testing.SynchronousExecutor
import androidx.work.testing.TestListenableWorkerBuilder
import androidx.work.testing.WorkManagerTestInitHelper
import app.devicecloud.backup.platform.AndroidNotifier
import app.devicecloud.backup.platform.CopyNowStarter
import app.devicecloud.backup.platform.WorkManagerScheduler
import app.devicecloud.engine.platform.LeaseKind
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.RunProgress
import app.devicecloud.engine.platform.RunRequest
import app.devicecloud.engine.platform.RunRequestReason
import app.devicecloud.engine.platform.StopReason
import app.devicecloud.engine.platform.fakes.InMemoryCredentialStore
import com.google.common.util.concurrent.ListenableFuture
import java.time.Duration
import java.util.concurrent.CompletableFuture
import java.util.concurrent.Executor
import java.util.concurrent.Future
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertSame
import org.junit.Assert.fail
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config

/** How Android carries a slice: the foreground of the work, the service and the job of «copy now». */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [29, 33, 36])
class RunPlatformTest {
    private val context: Application = ApplicationProvider.getApplicationContext()
    private lateinit var graph: AgentGraph
    private val foreground = mutableListOf<ForegroundInfo>()
    private var refusal: RuntimeException? = null

    private val updater = ForegroundUpdater { _, _, info ->
        refusal?.let { throw it }
        foreground += info
        done()
    }

    @Before
    fun start() {
        WorkManagerTestInitHelper.initializeTestWorkManager(
            context,
            Configuration.Builder().setExecutor(SynchronousExecutor()).build(),
        )
        AgentGraph.replaceForTest(context, InMemoryCredentialStore())
        graph = AgentGraph.of(context)
        graph.appVisible = { false }
    }

    @After
    fun stop() = AgentGraph.replaceForTest(null, null)

    private fun done(): ListenableFuture<Void> {
        val future: CompletableFuture<Void> = CompletableFuture.completedFuture(null)
        return object : ListenableFuture<Void>, Future<Void> by future {
            override fun addListener(listener: Runnable, executor: Executor) = executor.execute(listener)
        }
    }

    private val TIMED_OUT = "foreground.timedOutAt"

    private fun progress() = RunProgress("job", RunPhase.Uploading, 1, 10, 100, 1000)

    private fun exemptFromBatteryOptimization() =
        shadowOf(context.getSystemService(PowerManager::class.java))
            .setIgnoringBatteryOptimizations(context.packageName, true)

    private fun work(): ListenableWorker.Result = runBlocking {
        TestListenableWorkerBuilder<RunWorker>(context).setForegroundUpdater(updater).build().doWork()
    }

    /** What a slice of the work sees after asking to be promoted: the answer and whether it is still limited. */
    private fun promotion(): Pair<Boolean, Boolean> {
        var seen: Pair<Boolean, Boolean>? = null
        graph.runSlice = RunSlice { _, runContext ->
            seen = runContext.promoteToForeground(progress()) to (runContext.deadline != null)
            SliceOutcome.Done
        }
        work()
        assertNotNull("the slice did not run", seen)
        return seen!!
    }

    @Test
    fun anExemptAppPromotesItsWorkToADataSyncForegroundService() {
        exemptFromBatteryOptimization()

        assertEquals(true to false, promotion())
        assertEquals(
            listOf(AndroidNotifier.PROGRESS_NOTIFICATION_ID to ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC),
            foreground.map { it.notificationId to it.foregroundServiceType },
        )
    }

    @Test
    fun aVisibleAppPromotesItsWork() {
        graph.appVisible = { true }

        assertEquals(true to false, promotion())
    }

    @Test
    fun anAppThatMayNotStartAForegroundServiceRunsAShortSlice() {
        assertEquals(false to true, promotion())
        assertEquals(emptyList<ForegroundInfo>(), foreground)
    }

    @Test
    fun aRefusedForegroundServiceLeavesAShortSlice() {
        exemptFromBatteryOptimization()
        refusal = IllegalStateException("startForegroundService() not allowed")

        assertEquals(false to true, promotion())
    }

    private fun foregroundTimedOut(ago: Duration) = runBlocking {
        graph.store.transaction { putConfig(TIMED_OUT, Instant.now().minus(ago).toString()) }
    }

    private fun timeoutRemembered() = runBlocking { graph.store.transaction { config(TIMED_OUT) } } != null

    @Test
    fun aSpentForegroundQuotaLeavesAShortSliceThoughTheAppIsExempt() {
        exemptFromBatteryOptimization()
        foregroundTimedOut(Duration.ofHours(23))

        assertEquals(false to true, promotion())
        assertEquals(emptyList<ForegroundInfo>(), foreground)
    }

    @Test
    fun theForegroundQuotaIsBackADayLater() {
        exemptFromBatteryOptimization()
        foregroundTimedOut(Duration.ofHours(25))

        assertEquals(true to false, promotion())
    }

    @Test
    fun aVisibleAppPromotesAgainAfterTheTimeoutAndForgetsIt() {
        graph.appVisible = { true }
        foregroundTimedOut(Duration.ofHours(1))

        assertEquals(true to false, promotion())
        assertEquals(false, timeoutRemembered())
    }

    @Test
    fun theShellStartingForgetsTheTimeoutOfTheForegroundService() {
        foregroundTimedOut(Duration.ofHours(1))

        graph.ensurePeriodicTick()

        await("the timeout is forgotten") { !timeoutRemembered() }
    }

    @Test
    fun theNotificationStopsTheRunAndHidesItsContentOnTheLockScreen() {
        exemptFromBatteryOptimization()
        promotion()

        val notification = foreground.single().notification
        val stop = notification.actions.single()

        assertEquals(StopRunReceiver::class.java.name, shadowOf(stop.actionIntent).savedIntent.component?.className)
        assertEquals(Notification.VISIBILITY_PRIVATE, notification.visibility)
    }

    @Test
    fun stoppingFromTheNotificationStopsTheSliceInProgress() {
        val stop = graph.runControl.open()

        StopRunReceiver().onReceive(context, Intent(context, StopRunReceiver::class.java))

        assertEquals(StopReason.UserStopped, stop.requested().value)
    }

    @Test
    fun stoppingFromTheNotificationIsRememberedForTheOpenRun() {
        val open = LocalRun(
            "run", "job", 1, null, "scheduled", RunKind.Normal, RunPhase.Uploading, "scan", Instant.now(),
            null, null, null,
        )
        runBlocking { graph.store.transaction { putRun(open) } }

        StopRunReceiver().onReceive(context, Intent(context, StopRunReceiver::class.java))

        await("the stop is written down") {
            runBlocking { graph.store.transaction { config("scheduler.stoppedAt:job") } } != null
        }
    }

    @Test
    fun aNetworkFailureRetriesTheWork() {
        graph.runSlice = RunSlice { _, _ -> SliceOutcome.Wait(null) }

        assertEquals(ListenableWorker.Result.retry(), work())
    }

    @Test
    fun onlyTheForegroundTimeoutIsReportedAsSuch() = assertEquals(
        listOf(StopReason.ForegroundTimeout, StopReason.SystemStopped, StopReason.SystemStopped),
        listOf(-128, 0, 1).map(::workStopReason),
    )

    @Test
    fun onlyAStopOfTheUserFromTheTaskManagerCountsAsTheUser() = assertEquals(
        listOf(StopReason.UserStopped, StopReason.SystemStopped),
        listOf(JobParameters.STOP_REASON_USER, JobParameters.STOP_REASON_TIMEOUT).map(::jobStopReason),
    )

    private fun copyNow() =
        graph.background.enqueueUserInitiatedRun(RunRequest("job", RunRequestReason.UserInitiated, true, true))

    private fun works() = androidx.work.WorkManager.getInstance(context)
        .getWorkInfosForUniqueWork(WorkManagerScheduler.RUN).get()

    @Test
    @Config(sdk = [36])
    fun copyNowIsAUserInitiatedJobSinceApi34() {
        copyNow()

        val jobs = context.getSystemService(JobScheduler::class.java).allPendingJobs
        assertEquals("pending jobs", 1, jobs.size)
        val job = jobs.single()
        val network = checkNotNull(job.requiredNetwork)

        assertEquals(CopyNowJobService::class.java.name, job.service.className)
        assertEquals(true to "job", job.isUserInitiated to job.extras.getString(CopyNowStarter.EXTRA_JOB_ID))
        assertEquals(
            listOf(false, false, false),
            listOf(
                NetworkCapabilities.NET_CAPABILITY_NOT_METERED,
                NetworkCapabilities.NET_CAPABILITY_VALIDATED,
                NetworkCapabilities.NET_CAPABILITY_NOT_VPN,
            ).map(network::hasCapability),
        )
        assertEquals(0, works().size)
    }

    @Test
    @Config(sdk = [36])
    fun theUserInitiatedJobCarriesWhenTheUserAskedForTheCopy() {
        val before = System.currentTimeMillis()

        val job = userInitiated("job").single()

        val ordered = job.extras.getLong(CopyNowStarter.EXTRA_ORDERED_AT)
        assertTrue("$ordered", ordered in before..System.currentTimeMillis())
    }

    private fun userInitiated(vararg jobIds: String) = jobIds.map { jobId ->
        CopyNowStarter(context, CopyNowJobService::class.java, CopyNowService::class.java).start(jobId)
        context.getSystemService(JobScheduler::class.java).allPendingJobs
            .single { it.extras.getString(CopyNowStarter.EXTRA_JOB_ID) == jobId }
    }

    @Test
    @Config(sdk = [36])
    fun copyNowPressedTwiceDoesNotRescheduleTheJobInProgress() {
        val (first, second) = userInitiated("job", "job")

        assertSame(first, second)
    }

    @Test
    @Config(sdk = [36])
    fun twoJobsNeverShareTheIdOfTheirUserInitiatedJob() {
        // "Aa" and "BB" have the same hash code.
        userInitiated("Aa", "BB")

        val pending = context.getSystemService(JobScheduler::class.java).allPendingJobs

        assertEquals(2 to 2, pending.size to pending.map { it.id }.toSet().size)
    }

    @Test
    @Config(sdk = [29, 33])
    fun copyNowIsAForegroundServiceUpToApi33() {
        copyNow()

        val started = shadowOf(context).nextStartedService

        assertEquals(
            CopyNowService::class.java.name to "job",
            started?.component?.className to started?.getStringExtra(CopyNowStarter.EXTRA_JOB_ID),
        )
        assertEquals(0, works().size)
    }

    private fun startCopyNow() = Robolectric.buildService(
        CopyNowService::class.java,
        Intent(context, CopyNowService::class.java).putExtra(CopyNowStarter.EXTRA_JOB_ID, "job"),
    ).create().startCommand(0, 1).get()

    @Test
    @Config(sdk = [29, 33], shadows = [RefusedForeground::class])
    fun aServiceRefusedItsForegroundTakesTheProgressNotificationWithIt() {
        val manager = context.getSystemService(NotificationManager::class.java)
        val posted = CountDownLatch(1)
        graph.runSlice = RunSlice { _, _ ->
            // What the run does with each advance, foreground or not.
            val progress = Notification.Builder(context, "progress").setSmallIcon(android.R.drawable.stat_sys_upload).build()
            manager.notify(AndroidNotifier.PROGRESS_NOTIFICATION_ID, progress)
            posted.countDown()
            SliceOutcome.Done
        }

        val service = startCopyNow()

        await("the service stops") { shadowOf(service).isStoppedBySelf }
        assertEquals(0L, posted.count)
        assertEquals(emptyList<Int>(), manager.activeNotifications.map { it.id })
    }

    private fun await(what: String, condition: () -> Boolean) {
        val deadline = System.nanoTime() + Duration.ofSeconds(10).toNanos()
        while (!condition()) {
            shadowOf(Looper.getMainLooper()).idle()
            if (System.nanoTime() >= deadline) fail("never happened: $what")
            Thread.yield()
        }
    }

    @Test
    fun theServiceOfCopyNowRunsItsJobWithoutTimeLimitAndStops() {
        var seen: Triple<LeaseKind, String?, Any?>? = null
        graph.runSlice = RunSlice { permit, runContext ->
            seen = Triple(permit.kind, permit.request?.jobId, runContext.deadline)
            SliceOutcome.Done
        }

        val service = startCopyNow()

        assertEquals(AndroidNotifier.PROGRESS_NOTIFICATION_ID, shadowOf(service).lastForegroundNotificationId)
        await("the service stops") { shadowOf(service).isStoppedBySelf }
        assertEquals(Triple(LeaseKind.UserInitiated, "job", null), seen)
    }

    @Test
    @Config(sdk = [36])
    fun theTimeoutOfTheServiceStopsItAtOnceAndTellsTheEngine() {
        val started = CompletableDeferred<Unit>()
        val reason = CompletableDeferred<StopReason?>()
        val release = CompletableDeferred<Unit>()
        graph.runSlice = RunSlice { _, runContext ->
            started.complete(Unit)
            reason.complete(runContext.stopSignal.requested().first { it != null })
            release.await()
            SliceOutcome.Done
        }
        val service = startCopyNow()
        await("the slice starts") { started.isCompleted }

        service.onTimeout(1, ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC)
        val stopped = shadowOf(service).isForegroundStopped to shadowOf(service).isStoppedBySelf
        await("the engine is told") { reason.isCompleted }
        await("the timeout is remembered") { timeoutRemembered() }
        release.complete(Unit)

        assertEquals(true to true, stopped)
        assertEquals(StopReason.ForegroundTimeout, runBlocking { reason.await() })
    }

    /** A slice whose engine takes long to reach a safe point once stopped. */
    private fun slowToStop(release: CompletableDeferred<Unit>, started: CompletableDeferred<Unit>) {
        graph.stopBudget = 50.milliseconds
        graph.runSlice = RunSlice { _, _ ->
            started.complete(Unit)
            release.await()
            SliceOutcome.Done
        }
    }

    private fun pressStop() = StopRunReceiver().onReceive(context, Intent(context, StopRunReceiver::class.java))

    private fun leaseIsTaken(): Boolean = runBlocking {
        graph.runGate.tryAcquire(LeaseKind.Worker)?.also { graph.runGate.release(it) } == null
    }

    @Test
    fun theServiceStopsInTimeWhenTheEngineIsSlowToStop() {
        val release = CompletableDeferred<Unit>()
        val started = CompletableDeferred<Unit>()
        slowToStop(release, started)
        val service = startCopyNow()
        await("the slice starts") { started.isCompleted }

        pressStop()
        await("the service stops while the engine goes on") { shadowOf(service).isStoppedBySelf }
        val seen = shadowOf(service).isForegroundStopped to leaseIsTaken()
        release.complete(Unit)

        assertEquals(true to true, seen)
    }

    @Test
    @Config(sdk = [36])
    fun theJobIsFinishedInTimeWhenTheEngineIsSlowToStop() {
        val release = CompletableDeferred<Unit>()
        val started = CompletableDeferred<Unit>()
        slowToStop(release, started)
        val service = Robolectric.buildService(CopyNowJobService::class.java).create().get()
        val params = jobParameters(7, "job")
        service.onStartJob(params)
        await("the slice starts") { started.isCompleted }

        pressStop()
        await("the job is finished while the engine goes on") { shadowOf(service).isJobFinished }
        val taken = leaseIsTaken()
        release.complete(Unit)

        assertEquals(true, taken)
    }

    @Test
    fun theWorkEndsInTimeWhenTheEngineIsSlowToStop() {
        val release = CompletableDeferred<Unit>()
        val started = CompletableDeferred<Unit>()
        slowToStop(release, started)
        val result = java.util.concurrent.CompletableFuture<ListenableWorker.Result>()
        val worker = Thread { result.complete(work()) }.apply { start() }
        await("the slice starts") { started.isCompleted }

        pressStop()
        val ended = runCatching { result.get(5, java.util.concurrent.TimeUnit.SECONDS) }.getOrNull()
        val taken = leaseIsTaken()
        release.complete(Unit)
        worker.join()

        assertEquals(ListenableWorker.Result.success() to true, ended to taken)
    }

    private fun wakeLockOfCopyNow(): PowerManager.WakeLock? =
        ShadowPowerManager.getLatestWakeLock()?.takeIf { shadowOf(it).tag == "devicecloud:copy-now" }

    @Test
    fun theServiceOfCopyNowKeepsTheDeviceAwakeOnlyWhileItCopies() {
        var held: Boolean? = null
        graph.runSlice = RunSlice { _, _ ->
            held = wakeLockOfCopyNow()?.isHeld
            SliceOutcome.Done
        }

        val service = startCopyNow()
        await("the service stops") { shadowOf(service).isStoppedBySelf }
        await("the lock is released") { wakeLockOfCopyNow()?.isHeld != true }

        assertEquals(true, held)
    }

    @Test
    fun theWakeLockOfCopyNowExpiresThoughTheCopyNeverEnds() {
        val release = CompletableDeferred<Unit>()
        val started = CompletableDeferred<Unit>()
        slowToStop(release, started)
        startCopyNow()
        await("the slice starts") { started.isCompleted }

        val before = wakeLockOfCopyNow()?.isHeld
        ShadowSystemClock.advanceBy(Duration.ofHours(6).plusSeconds(1))
        val after = wakeLockOfCopyNow()?.isHeld
        release.complete(Unit)

        assertEquals(true to false, before to after)
    }

    @Test
    @Config(sdk = [36])
    fun theWakeLockOfCopyNowOutlivesTheTimeoutOfTheServiceUntilTheEngineEnds() {
        val release = CompletableDeferred<Unit>()
        val started = CompletableDeferred<Unit>()
        slowToStop(release, started)
        val service = startCopyNow()
        await("the slice starts") { started.isCompleted }

        service.onTimeout(1, ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC)
        val writing = wakeLockOfCopyNow()?.isHeld
        release.complete(Unit)
        await("the lock is released") { wakeLockOfCopyNow()?.isHeld != true }

        assertEquals(true, writing)
    }

    /** JobParameters has no public constructor: only the two fields the service reads are filled. */
    private fun jobParameters(id: Int, jobId: String): JobParameters {
        val unsafe = Class.forName("sun.misc.Unsafe").getDeclaredField("theUnsafe")
            .apply { isAccessible = true }.get(null)
        val params = unsafe.javaClass.getMethod("allocateInstance", Class::class.java)
            .invoke(unsafe, JobParameters::class.java) as JobParameters
        ReflectionHelpers.setField(params, "jobId", id)
        ReflectionHelpers.setField(params, "extras", PersistableBundle().apply { putString(CopyNowStarter.EXTRA_JOB_ID, jobId) })
        return params
    }

    /** The Jobs whose «copy now» has been asked of the system, by the job of API 34+ or by the service. */
    private fun askedToCopy(): Set<String?> = if (Build.VERSION.SDK_INT >= 34) {
        context.getSystemService(JobScheduler::class.java).allPendingJobs
            .map { it.extras.getString(CopyNowStarter.EXTRA_JOB_ID) }.toSet()
    } else {
        generateSequence { shadowOf(context).nextStartedService }
            .map { it.getStringExtra(CopyNowStarter.EXTRA_JOB_ID) }.toSet()
    }

    private fun jobsOfTheDevice() = runBlocking {
        graph.store.transaction {
            replaceJobs(
                listOf("job" to true, "other" to true, "off" to false)
                    .map { (id, enabled) -> JobCopy(id, 1, enabled, "{}", Instant.EPOCH) },
            )
        }
    }

    @Test
    fun copiesNowTheJobThePageNames() {
        jobsOfTheDevice()

        runBlocking { AgentRunCommands(graph).runNow("other") }

        assertEquals(setOf<String?>("other"), askedToCopy())
    }

    @Test
    fun copiesNowEveryEnabledJobWhenThePageNamesNone() {
        jobsOfTheDevice()

        runBlocking { AgentRunCommands(graph).runNow(null) }

        assertEquals(setOf<String?>("job", "other"), askedToCopy())
    }

    @Test
    fun stopsWhatRunsAndWhatWasAskedForWhenThePageSaysSo() {
        val stop = graph.runControl.open()
        runBlocking { graph.store.transaction { putPendingUserRun(PendingUserRun("other", Instant.EPOCH)) } }

        runBlocking { AgentRunCommands(graph).stop() }

        assertEquals(StopReason.UserStopped, stop.requested().value)
        assertEquals(emptyList<PendingUserRun>(), runBlocking { graph.store.transaction { pendingUserRuns() } })
    }

    @Test
    @Config(sdk = [36])
    fun stoppingAlsoCancelsTheCopiesTheSystemHasNotStartedYet() {
        jobsOfTheDevice()
        runBlocking { AgentRunCommands(graph).runNow(null) }
        val system = context.getSystemService(JobScheduler::class.java)
        // Not one of ours: WorkManager numbers its own from zero.
        system.schedule(android.app.job.JobInfo.Builder(7, ComponentName(context, "other.Service")).setMinimumLatency(1).build())
        val running = system.allPendingJobs.first { it.extras.getString(CopyNowStarter.EXTRA_JOB_ID) == "job" }
        graph.runSlice = RunSlice { _, run ->
            run.stopSignal.requested().first { it != null }
            SliceOutcome.Done
        }
        val service = Robolectric.buildService(CopyNowJobService::class.java).create().get()
        service.onStartJob(jobParameters(running.id, "job"))

        runBlocking { AgentRunCommands(graph).stop() }

        // The one under way stops by itself at a safe point, and then tells the system.
        assertEquals(setOf(7, running.id), system.allPendingJobs.map { it.id }.toSet())
    }

    @Test
    @Config(sdk = [36])
    fun copyNowAfterStoppingDoesNotLeaveTheOrderToTheCopyThatIsStopping() {
        jobsOfTheDevice()
        val system = context.getSystemService(JobScheduler::class.java)
        runBlocking { AgentRunCommands(graph).runNow("job") }
        val running = system.allPendingJobs.single()
        val left = CompletableDeferred<Unit>()
        graph.runSlice = RunSlice { _, _ ->
            left.await()
            SliceOutcome.Done
        }
        val service = Robolectric.buildService(CopyNowJobService::class.java).create().get()
        service.onStartJob(jobParameters(running.id, "job"))

        runBlocking {
            AgentRunCommands(graph).stop()
            AgentRunCommands(graph).runNow("job")
        }

        val pending = system.allPendingJobs.filter { it.extras.getString(CopyNowStarter.EXTRA_JOB_ID) == "job" }
        left.complete(Unit)
        assertEquals("the one that is stopping and the new one", 2, pending.size)
    }

    @Test
    fun handsTheProgressOfASliceToTheShell() {
        val reported = RunProgress("job", RunPhase.Uploading, 2, 5, 20, 50)
        val heard = mutableListOf<RunProgress>()
        graph.runSlice = RunSlice { _, execution ->
            execution.reportProgress(reported)
            SliceOutcome.Done
        }

        runBlocking {
            val listening = launch(Dispatchers.Unconfined) { graph.runProgress.collect { heard.add(it) } }
            graph.copyNow("job", context, graph.runControl.open())
            yield()
            listening.cancel()
        }

        assertEquals(listOf(reported), heard)
    }
}

@Implements(Service::class)
class RefusedForeground : ShadowService() {
    @Implementation
    override fun startForeground(id: Int, notification: Notification, foregroundServiceType: Int): Unit =
        throw IllegalStateException("Time limit already exhausted")
}
