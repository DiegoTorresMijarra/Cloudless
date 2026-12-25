package app.devicecloud.engine.alert

import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.Notifier
import app.devicecloud.engine.session.SessionState

/** Which local alerts are due, from what `state.db` holds (app-android.md §10). */
class AlertRules(
    private val store: EngineStateStore,
    private val clock: EngineClock,
    private val notifier: Notifier,
    private val appVersion: String,
    private val sessionState: suspend () -> SessionState?,
) {
    suspend fun evaluate() = Unit
}
