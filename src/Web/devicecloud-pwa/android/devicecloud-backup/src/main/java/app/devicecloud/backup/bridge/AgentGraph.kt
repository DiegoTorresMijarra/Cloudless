package app.devicecloud.backup.bridge

import android.app.ActivityManager
import android.app.Application
import android.content.Context
import android.content.pm.ApplicationInfo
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
import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.platform.AppEnvironment
import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.CredentialUnreadable
import app.devicecloud.engine.platform.DeviceConditions
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.SourceReader
import kotlin.time.Duration
import kotlin.time.Duration.Companion.seconds
import kotlinx.coroutines.delay
import kotlinx.coroutines.sync.Mutex

/**
 * The one composition root of the process: there is a single `EngineStateStore` in it, and none in the
 * isolated process of the sign-in (ADR-0034).
 */
class AgentGraph private constructor(context: Context, private val vault: CredentialStore) {
    val store: EngineStateStore = SqliteEngineStateStore(context, vault)
    val allowLoopbackHttp: Boolean = context.applicationInfo.flags and ApplicationInfo.FLAG_DEBUGGABLE != 0

    val conditions: DeviceConditions = AndroidDeviceConditions(context)
    val environment: AppEnvironment = AndroidAppEnvironment(context)
    val clock: EngineClock = AndroidEngineClock()

    /** Creates the notification channels on first use. */
    val notifier: AndroidNotifier by lazy { AndroidNotifier(context) }

    /** `link` (0247) holds it while it saves the Device, and then invalidates [serverUrlCache]. */
    val linkLock = Mutex()
    val serverUrlCache = ServerUrlCache()

    val background: WorkManagerScheduler by lazy {
        WorkManagerScheduler(
            WorkManager.getInstance(context),
            TickWorker::class.java,
            RunWorker::class.java,
            CopyNowStarter(context, CopyNowJobService::class.java, CopyNowService::class.java),
        )
    }
    val runGate by lazy { RunGate(store, clock, environment.processBootId) }
    internal val runControl = RunControl()

    /** Whether an activity of the app is on screen, one of the cases that may start a foreground service. */
    internal var appVisible: () -> Boolean = ::processVisible

    /** The slice of the engine; empty until it is wired. */
    /** The readers of the sources; a test puts its own. */
    internal var sourceReaders: () -> List<SourceReader> = {
        listOf(MediaStoreSourceReader(context), SafSourceReader(context), PathSourceReader(context))
    }

    /** How the slice waits for its deadline and between two reports of progress. */
    internal var deadlineWait: suspend (Duration) -> Unit = { delay(it) }
    internal var progressWait: suspend () -> Unit = { delay(1.seconds) }

    internal var runSlice = RunSlice { _, _ -> SliceOutcome.Done }
    internal val jobs by lazy {
        JobTicks(vault, store, clock, environment, ::serverUrls, { background }, allowLoopbackHttp, conditions)
    }

    internal fun sliceRunner() = SliceRunner(runGate, runSlice, conditions, clock, jobs::jobInfo)

    /** The shell asks on every start: a forced stop cancels the works (§7.4). */
    fun ensurePeriodicTick() = background.ensurePeriodicTick(TICK_MINUTES)

    fun configurator(confirmation: ServerConfirmation) = ShellConfigurator(
        store, ::linkedServers, OpenIdProbe(), confirmation, allowLoopbackHttp, linkLock, serverUrlCache,
    )

    suspend fun serverUrls(): List<String> = configurator { false }.serverUrls()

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
