package app.devicecloud.backup.bridge

import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.session.DeviceSession
import app.devicecloud.engine.session.UnlinkMode
import kotlinx.coroutines.sync.Mutex
import java.util.concurrent.atomic.AtomicBoolean

/** The session with the configured server and the host shown to the user. */
data class ServerSession(val session: DeviceSession, val host: String)

/** `link` and `unlink` of the bridge (app-android.md §9). */
class DeviceLinker(
    private val sessions: suspend () -> ServerSession?,
    private val store: EngineStateStore,
    private val linkLock: Mutex,
    private val cache: ServerUrlCache,
    private val confirmation: LinkConfirmation,
    /** One dialog at a time, for the whole process. */
    private val busy: AtomicBoolean,
    /** Cancels the live Run and the work of WorkManager. */
    private val stopWork: suspend () -> Unit,
    /** Schedules the work again; with a new link it also asks for the Jobs. */
    private val startWork: suspend () -> Unit,
    private val fallbackName: String,
) {
    /** The `deviceId` of the confirmed link. */
    suspend fun link(code: String, deviceName: String): String = ""

    suspend fun unlink(mode: UnlinkMode) = Unit

    companion object {
        /** Key of `state.db` with the name the Device was linked with. */
        const val DEVICE_NAME = "bridge.device_name"
    }
}
