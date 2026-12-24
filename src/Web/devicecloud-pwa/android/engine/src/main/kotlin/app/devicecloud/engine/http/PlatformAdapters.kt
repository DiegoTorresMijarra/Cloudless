package app.devicecloud.engine.http

import app.devicecloud.engine.platform.AppEnvironment
import app.devicecloud.engine.platform.EngineClock

/** The channel on the clock of the engine; its waits stay blocking and cancellable. */
class EngineChannelClock(private val clock: EngineClock) : ChannelClock by SystemChannelClock

fun AppEnvironment.agentIdentity(): AgentIdentity = AgentIdentity("", "")
