package app.devicecloud.backup.bridge

import app.devicecloud.engine.platform.StopSignal
import java.time.Instant
import java.util.concurrent.ConcurrentHashMap
import kotlinx.coroutines.withTimeoutOrNull
import app.devicecloud.engine.protocol.v1.CancelRunRequest
import app.devicecloud.engine.schedule.TickResult
import app.devicecloud.backup.platform.SafPermissions
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.RunProgress
import kotlinx.coroutines.channels.BufferOverflow
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.Job
import app.devicecloud.engine.schedule.holdStoppedRuns
import android.app.ActivityManager
import android.app.Application
import android.app.NotificationManager
import android.content.Context
import android.content.pm.ApplicationInfo
import android.util.Log
import androidx.work.WorkManager
import app.devicecloud.backup.platform.AndroidAppEnvironment
import app.devicecloud.backup.platform.AndroidDeviceConditions
import app.devicecloud.backup.platform.AndroidEngineClock
import app.devicecloud.backup.platform.AndroidNotifier
import app.devicecloud.backup.platform.CopyNowStarter
import app.devicecloud.backup.platform.KeystoreCredentialStore
import app.devicecloud.backup.platform.MediaStoreSourceReader
import app.devicecloud.backup.platform.PathSourceReader
import app.devicecloud.backup.platform.SafSourceReader
import app.devicecloud.backup.platform.SqliteEngineStateStore
import app.devicecloud.backup.platform.WorkManagerScheduler
import app.devicecloud.engine.alert.AlertRules
import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.http.AgentIdentity
import app.devicecloud.engine.http.ServerAddresses
import app.devicecloud.engine.platform.AppEnvironment
import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.CredentialUnreadable
import app.devicecloud.engine.platform.DeviceConditions
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.StopReason
import app.devicecloud.engine.session.DeviceSession
import app.devicecloud.engine.session.SessionState
import java.util.concurrent.atomic.AtomicBoolean
import kotlin.time.Duration
import kotlin.time.Duration.Companion.seconds
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.withContext

/**
 * The one composition root of the process: there is a single `EngineStateStore` in it, and none in the
 * isolated process of the sign-in (ADR-0034).
 */
class AgentGraph private constructor(private val context: Context, private val vault: CredentialStore) {
    internal val watched = WatchedStateStore(SqliteEngineStateStore(context, vault))
    val store: EngineStateStore = watched
    val allowLoopbackHttp: Boolean = context.applicationInfo.flags and ApplicationInfo.FLAG_DEBUGGABLE != 0

    val conditions: DeviceConditions = AndroidDeviceConditions(context)
    val environment: AppEnvironment = AndroidAppEnvironment(context)
    val clock: EngineClock = AndroidEngineClock()

    /** Creates the notification channels on first use. */
    val notifier: AndroidNotifier by lazy { AndroidNotifier(context) }

    /** The local alerts (§10): what is new is shown and what is resolved taken back. */
    internal val alerts by lazy {
        AlertRules(store, clock, notifier, environment.appVersion) {
            // Without a server there is nothing linked.
            serverSession()?.session?.status()?.state ?: SessionState.None
        }
    }

    /** Looks at what there is to alert of. A failure never reaches the caller: the next look finds the same. */
    internal suspend fun showAlerts() {
        try {
            alerts.evaluate()
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            Log.w("DeviceCloud", "The alerts could not be looked at: ${e.javaClass.simpleName}")
        }
    }

    /** `link` (0246) holds it while it saves the Device, and then invalidates [serverUrlCache]. */
    val linkLock = Mutex()
    val serverUrlCache = ServerUrlCache()

    val background: WorkManagerScheduler by lazy {
        WorkManagerScheduler(
            WorkManager.getInstance(context),
            TickWorker::class.java,
            RunWorker::class.java,
            copyNowStarter,
        )
    }
    /** What tells the leases of this process from those of one that died; replaced in the tests. */
    internal var bootId: () -> String = { environment.processBootId }
    val runGate by lazy { RunGate(store, clock, bootId()) }
    internal val runControl = RunControl()

    /** What the slices report, for the shell. Nobody listening, nothing is kept. */
    internal val runProgress =
        MutableSharedFlow<RunProgress>(extraBufferCapacity = 1, onBufferOverflow = BufferOverflow.DROP_OLDEST)

    /** A slice closed or the runs were stopped: what the page reads with `getDeviceStatus` is another. */
    internal val statusChanges = MutableSharedFlow<Unit>(extraBufferCapacity = 1, onBufferOverflow = BufferOverflow.DROP_OLDEST)

    /** How long a stopped run keeps its notification and its component (app-android.md §7.3). */
    internal var stopBudget = SliceLimits.OnTimeoutStopBudget

    /** Whether an activity of the app is on screen, one of the cases that may start a foreground service. */
    internal var appVisible: () -> Boolean = ::processVisible

    /** The readers of the sources; a test puts its own. */
    internal var sourceReaders: () -> List<SourceReader> = {
        listOf(MediaStoreSourceReader(context), SafSourceReader(context), PathSourceReader(context))
    }

    /** How the slice waits for its deadline and between two reports of progress. */
    internal var deadlineWait: suspend (Duration) -> Unit = { delay(it) }
    internal var progressWait: suspend () -> Unit = { delay(1.seconds) }

    internal var runSlice: RunSlice = RunSlice { permit, context -> BackupSlice(this).run(permit, context) }
    internal val jobs by lazy {
        JobTicks(
            vault, store, clock, environment, { serverSession()?.session }, { background }, conditions,
            onPass = ::showAlerts,
        )
    }

    internal val updates by lazy {
        agentUpdates(context, environment, store, notifier, clock, jobs::channel)
    }

    internal fun sliceRunner(): SliceRunner {
        // The deletions a plan leaves waiting are told when its uploads start, which may take long.
        val uploading = ConcurrentHashMap.newKeySet<String>()
        return SliceRunner(
            runGate,
            runSlice,
            conditions,
            clock,
            jobs::jobInfo,
            userStopped = ::holdWhatWasStopped,
            foregroundTimedOut = { store.foregroundTimedOut(clock) },
            onProgress = {
                runProgress.tryEmit(it)
                if (it.phase == RunPhase.Uploading && uploading.add(it.jobId)) processScope.launch { showAlerts() }
            },
            onClosed = {
                statusChanges.tryEmit(Unit)
                showAlerts()
            },
        )
    }

    /**
     * The user-initiated jobs that are running, each with its stop: the rest of ours are still waiting for the
     * system, and one asked to stop takes no more orders.
     */
    internal val systemCopies: MutableMap<Int, StopSignal> = ConcurrentHashMap()

    private val copyNowStarter = CopyNowStarter(
        context,
        CopyNowJobService::class.java,
        CopyNowService::class.java,
        stopping = { systemCopies.filterValues { it.requested().value != null }.keys },
    ) { clock.wallNow() }

    /** When the user last stopped the runs: what was asked for before does not start by itself later. */
    @Volatile
    private var userStoppedAt: Instant? = null

    /** «Detener» of the user (§7.5): written down at once, since the process may not outlive the slice. */
    internal fun stopByUser(): Job {
        userStoppedAt = clock.wallNow()
        runControl.stop(StopReason.UserStopped)
        copyNowStarter.cancelWaiting(systemCopies.keys)
        return processScope.launch {
            holdWhatWasStopped()
            statusChanges.tryEmit(Unit)
        }
    }

    private suspend fun holdWhatWasStopped() {
        store.holdStoppedRuns(clock)
        val stoppedAt = userStoppedAt ?: return
        store.transaction {
            pendingUserRuns().filter { it.requestedAt <= stoppedAt }.forEach { deletePendingUserRun(it.jobId) }
        }
    }

    /** The shell asks on every start: a forced stop cancels the works (§7.4). */
    fun ensurePeriodicTick() {
        background.ensurePeriodicTick(TICK_MINUTES)
        // The shell is on screen, which gives the quota of the foreground back.
        processScope.launch { store.forgetForegroundTimeout() }
    }

    /** `refreshJobs`: asks now and lets go of the folders that no Job reads any more. */
    suspend fun refreshJobs(): TickResult = jobs.refreshAndTidy(SafPermissions(context))

    fun configurator(confirmation: ServerConfirmation) = ShellConfigurator(
        store, ::linkedServers, OpenIdProbe(), confirmation, allowLoopbackHttp, linkLock, serverUrlCache, dialogOpen,
    )

    suspend fun serverUrls(): List<String> = configurator { false }.serverUrls()

    /** For what has to end even when the activity that asked for it goes away. */
    val processScope = CoroutineScope(SupervisorJob() + Dispatchers.Default + logged)

    /** One dialog of `configure`, `link` or `unlink` in the process, whatever instance of the plugin asks. */
    internal val dialogOpen = AtomicBoolean()

    /** How long `unlink` waits for the live Run to stop. */
    internal var unlinkWait: java.time.Duration = java.time.Duration.ofSeconds(30)

    /** What an unlink waits for the server to take the cancellation of the open Runs. */
    @Volatile
    internal var cancelWait: java.time.Duration = java.time.Duration.ofSeconds(10)

    private var deviceSession: Pair<List<String>, ServerSession>? = null

    /** Runs [block] once the live Run has stopped, keeping any other from starting (§8.5). */
    private suspend fun withoutRuns(block: suspend () -> Unit) {
        val ran = runGate.whileShut(unlinkWait, { runControl.stop(StopReason.Unlinked) }, block)
        if (!ran) throw BridgeError("run_in_progress")
    }

    /**
     * Cancels on the server the Runs still open, with a slice behind them or without one. What has not been answered after
     * [cancelWait], as without network, is left to the server, which abandons those Runs by itself.
     */
    private suspend fun cancelOpenRuns() {
        val cancelling = processScope.launch(Dispatchers.IO) {
            val open = store.transaction { unfinishedRuns() }.mapNotNull { it.serverRunId }
            if (open.isEmpty()) return@launch
            val client = runCatching { jobs.link()?.client }.getOrNull() ?: return@launch
            for (runId in open) runCatching { client.cancel(runId, CancelRunRequest(false, "user_stopped")) }
        }
        withTimeoutOrNull(cancelWait.toMillis()) { cancelling.join() }
    }

    fun linker(confirmation: LinkConfirmation, fallbackName: String) = DeviceLinker(
        ::serverSession, store, linkLock, serverUrlCache, confirmation, dialogOpen,
        stopWork = {
            withContext(Dispatchers.IO) {
                val works = WorkManager.getInstance(context)
                works.cancelUniqueWork(WorkManagerScheduler.TICK).result.get()
                works.cancelUniqueWork(WorkManagerScheduler.RUN).result.get()
            }
        },
        startWork = {
            ensurePeriodicTick()
            // Not waited for: it may take as long as the network does, and fails to the periodic tick.
            processScope.launch { runCatching { jobs.refresh() } }
        },
        fallbackName = fallbackName,
        withoutRuns = ::withoutRuns,
        cancelOpenRuns = ::cancelOpenRuns,
        // The alerts go once nothing of the old link is left, and then the page is told.
        linkChanged = {
            showAlerts()
            statusChanges.tryEmit(Unit)
        },
        cancelWaitingCopies = { copyNowStarter.cancelWaiting(systemCopies.keys) },
    )

    fun statusReport() = DeviceStatusReport(
        ::serverSession, store, AndroidSourceAccess(context), conditions,
        { context.getSystemService(NotificationManager::class.java).areNotificationsEnabled() }, clock,
    )

    /**
     * The one `DeviceSession` of the process, for the bridge, the works and the engine: the tokens at hand and a
     * credential still to be saved live in it (ADR-0033). The addresses only change while nothing is linked.
     */
    internal suspend fun serverSession(): ServerSession? {
        val urls = serverUrls()
        if (urls.isEmpty()) return null
        // The credential writes them with a trailing slash and the configuration without it.
        val key = urls.map { ServerUrl.parse(it, allowLoopbackHttp)?.origin ?: it }
        return synchronized(dialogOpen) {
            deviceSession?.takeIf { it.first == key }?.second ?: run {
                val servers = try {
                    ServerAddresses(urls.first(), urls.getOrNull(1), allowLoopbackHttp)
                } catch (_: IllegalArgumentException) {
                    return@synchronized null
                }
                val hosts = urls.map { ServerUrl.parse(it, allowLoopbackHttp)?.authority ?: return@synchronized null }
                val agent = AgentIdentity(environment.appVersion, environment.abi)
                ServerSession(DeviceSession(servers, agent, vault, store, clock), hosts.first(), hosts.getOrNull(1))
                    .also { deviceSession = key to it }
            }
        }
    }

    private suspend fun linkedServers(): List<String>? = try {
        vault.load()?.serverUrls
    } catch (_: CredentialUnreadable) {
        // A credential that cannot be read is still a linked Device.
        emptyList()
    }

    companion object {
        /** `TickInterval` (§15). */
        private const val TICK_MINUTES = 15

        @Volatile
        private var instance: AgentGraph? = null

        fun of(context: Context): AgentGraph {
            requireAgentProcess(Application.getProcessName())
            return instance ?: synchronized(this) {
                instance ?: build(context.applicationContext).also { instance = it }
            }
        }

        private fun build(context: Context) = AgentGraph(context, KeystoreCredentialStore(context))

        /** For the tests of the works: there is no Android Keystore under Robolectric. Null forgets the graph. */
        internal fun replaceForTest(context: Context?, vault: CredentialStore?) = synchronized(this) {
            instance = if (context != null && vault != null) AgentGraph(context, vault) else null
        }

        internal fun requireAgentProcess(processName: String) =
            check(!processName.endsWith(":auth")) { "The sign-in process has no access to the Agent" }
    }
}

private fun processVisible(): Boolean {
    val state = ActivityManager.RunningAppProcessInfo()
    ActivityManager.getMyMemoryState(state)
    return state.importance <= ActivityManager.RunningAppProcessInfo.IMPORTANCE_VISIBLE
}
