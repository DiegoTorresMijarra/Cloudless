package app.devicecloud.backup.bridge

import android.content.Context
import app.devicecloud.engine.platform.DeviceConditions
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EngineStateStore
import com.getcapacitor.JSObject

/** What a source lacks to be read (app-android.md §4.3). */
fun interface SourceAccess {
    fun missing(clientPath: String): List<String>
}

class AndroidSourceAccess(private val context: Context) : SourceAccess {
    override fun missing(clientPath: String): List<String> = emptyList()
}

/** The answer of `getDeviceStatus`: built field by field, so that nothing else can leave. */
class DeviceStatusReport(
    private val sessions: suspend () -> ServerSession?,
    private val store: EngineStateStore,
    private val access: SourceAccess,
    private val conditions: DeviceConditions,
    private val notificationsAllowed: () -> Boolean,
    private val clock: EngineClock,
) {
    suspend fun read(): JSObject = JSObject()
}
