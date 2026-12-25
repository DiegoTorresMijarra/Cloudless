package app.devicecloud.backup.bridge

import android.app.Application
import android.content.Context
import android.content.pm.ApplicationInfo
import app.devicecloud.backup.platform.AndroidAppEnvironment
import app.devicecloud.backup.platform.AndroidDeviceConditions
import app.devicecloud.backup.platform.AndroidEngineClock
import app.devicecloud.backup.platform.AndroidNotifier
import app.devicecloud.backup.platform.KeystoreCredentialStore
import app.devicecloud.backup.platform.SqliteEngineStateStore
import app.devicecloud.engine.platform.AppEnvironment
import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.CredentialUnreadable
import app.devicecloud.engine.platform.DeviceConditions
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EngineStateStore
import kotlinx.coroutines.sync.Mutex

/**
 * The one composition root of the process: there is a single `EngineStateStore` in it, and none in the
 * isolated process of the sign-in (ADR-0034).
 */
class AgentGraph private constructor(context: Context) {
    private val vault: CredentialStore = KeystoreCredentialStore(context)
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
        @Volatile
        private var instance: AgentGraph? = null

        fun of(context: Context): AgentGraph {
            requireAgentProcess(Application.getProcessName())
            return instance ?: synchronized(this) {
                instance ?: AgentGraph(context.applicationContext).also { instance = it }
            }
        }

        internal fun requireAgentProcess(processName: String) =
            check(!processName.endsWith(":auth")) { "The sign-in process has no access to the Agent" }
    }
}
