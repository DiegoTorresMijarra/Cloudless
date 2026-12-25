package app.devicecloud.engine.tus

import app.devicecloud.engine.platform.SourceRef
import app.devicecloud.engine.platform.StopController
import app.devicecloud.engine.platform.StopReason
import app.devicecloud.engine.platform.fakes.FakeFileSystem
import app.devicecloud.engine.platform.fakes.InMemorySourceReader
import java.io.EOFException
import java.time.Instant
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Test

/** The joins between the upload and the platform: the content of a `ReadHandle` and the stop signal. */
class UploadSourceTest {
    private val files = FakeFileSystem().apply { mount("primary"); write("primary", "DCIM/a.txt", "0123456789".toByteArray(), Instant.EPOCH) }
    private val source = InMemorySourceReader(files).uploadSource(SourceRef("mem-tree://primary/DCIM"), "a.txt")

    @Test
    fun `The content starts at the offset that was asked`() {
        assertEquals("456789", source.open(4).use { it.readBytes().decodeToString() })
        assertEquals("0123456789", source.open(0).use { it.readBytes().decodeToString() })
    }

    @Test
    fun `A file shorter than what was already sent is an error`() {
        assertThrows(EOFException::class.java) { source.open(11) }
    }

    @Test
    fun `The first reason to stop stays`() {
        val stop = StopController()

        stop.stop(StopReason.UserStopped)
        stop.stop(StopReason.Unlinked)

        assertEquals(StopReason.UserStopped, stop.requested().value)
    }
}
