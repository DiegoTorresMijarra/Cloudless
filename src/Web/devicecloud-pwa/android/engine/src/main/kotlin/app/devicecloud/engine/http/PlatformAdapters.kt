package app.devicecloud.engine.http

import app.devicecloud.engine.platform.AppEnvironment
import app.devicecloud.engine.platform.EngineClock
import java.time.Instant
import kotlin.time.Duration
import kotlin.time.toKotlinDuration

/** The channel on the clock of the engine; its waits stay blocking and cancellable. */
class EngineChannelClock(private val clock: EngineClock) : ChannelClock by SystemChannelClock {
    override fun elapsed(): Duration = clock.elapsedRealtime().toKotlinDuration()

    override fun now(): Instant = clock.wallNow()
}

fun AppEnvironment.agentIdentity(): AgentIdentity = AgentIdentity(appVersion, abi)
