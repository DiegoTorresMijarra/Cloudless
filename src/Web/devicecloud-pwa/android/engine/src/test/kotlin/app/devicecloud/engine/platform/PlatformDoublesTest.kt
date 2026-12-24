package app.devicecloud.engine.platform

import app.devicecloud.engine.platform.fakes.FakeEngineClock
import app.devicecloud.engine.platform.fakes.RecordingBackgroundScheduler
import java.time.Duration
import java.time.Instant
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Test

class PlatformDoublesTest {
    @Test
    fun clockOnlyMovesWhenTold() {
        val start = Instant.parse("2026-02-03T04:05:06Z")
        val clock = FakeEngineClock(start)

        clock.advance(Duration.ofMinutes(8))
        clock.setWall(start.minusSeconds(3600))

        assertEquals(Duration.ofMinutes(8), clock.elapsedRealtime())
        assertEquals(start.minusSeconds(3600), clock.wallNow())
    }

    @Test
    fun schedulerRecordsWhatWasEnqueued() {
        val scheduler = RecordingBackgroundScheduler()
        val run = RunRequest("j1", RunRequestReason.Schedule, requiresCharging = true)
        val manual = RunRequest("j2", RunRequestReason.UserInitiated)

        scheduler.ensurePeriodicTick(60)
        scheduler.enqueueRun(run)
        scheduler.enqueueUserInitiatedRun(manual)

        assertEquals(listOf(60), scheduler.periodicTicks)
        assertEquals(listOf(run), scheduler.runs)
        assertEquals(listOf(manual), scheduler.userInitiatedRuns)
    }

    @Test
    fun probeCacheProbesOncePerSourceAndVolumeAndForgetsFailures() {
        val source = SourceRef("content://x")
        val cache = ProbeCache(emptyMap())
        var calls = 0

        runBlocking {
            runCatching { cache.probe(source, null) { error("I/O") } }
            repeat(2) {
                cache.probe(source, null) {
                    calls++
                    SourceProbe.NotFound
                }
            }
            cache.probe(source, "sd") {
                calls++
                SourceProbe.NotFound
            }
        }

        assertEquals(2, calls)
    }

    @Test
    fun textFormOfTheCredentialNeverHasTheToken() {
        val credential = StoredCredential("rt-secret", "d", listOf("https://a"), Instant.EPOCH)

        assertFalse(credential.toString().contains("rt-secret"))
    }
}
