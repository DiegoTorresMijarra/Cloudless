package app.devicecloud.engine.http

import app.devicecloud.engine.platform.AppEnvironment
import app.devicecloud.engine.platform.EnginePaths
import app.devicecloud.engine.platform.fakes.FakeEngineClock
import java.time.Instant
import kotlin.time.Duration.Companion.seconds
import org.junit.Assert.assertEquals
import org.junit.Test

class PlatformAdaptersTest {
    @Test
    fun theChannelReadsTheClockOfTheEngine() {
        val engine = FakeEngineClock(Instant.parse("2001-02-03T04:05:06Z"))
        engine.advance(java.time.Duration.ofSeconds(7))

        val clock = EngineChannelClock(engine)

        assertEquals(Instant.parse("2001-02-03T04:05:13Z"), clock.now())
        assertEquals(7.seconds, clock.elapsed())
    }

    @Test
    fun theAgentIdentityComesFromTheEnvironment() {
        val environment = object : AppEnvironment {
            override val appVersion = "1.2.3"
            override val versionCode = 4L
            override val abi = "arm64-v8a"
            override val sdkInt = 36
            override val paths = EnginePaths("/none")
            override val processBootId = "boot"
            override val legacyExternalStorage = false
        }

        assertEquals("devicecloud-android/1.2.3 (android; arm64)", environment.agentIdentity().header)
    }
}
