package app.devicecloud.engine.update

import app.devicecloud.engine.http.ChannelHarness
import java.io.File
import java.io.FilterOutputStream
import java.io.IOException
import okhttp3.mockwebserver.SocketPolicy
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class ApkDownloaderTest {
    @get:Rule val http = ChannelHarness()
    @get:Rule val temporary = TemporaryFolder()

    private val directory by lazy { File(temporary.root, "updates") }
    private val offer = offerOf()
    private val downloader by lazy { ApkDownloader({ http.channel }) }

    private fun files() = directory.listFiles().orEmpty().map { it.name }.sorted()

    private fun failure(downloader: ApkDownloader = this.downloader, offer: UpdateOffer = this.offer) =
        (runCatching { downloader.download(offer, directory) }.exceptionOrNull() as? UpdateException)?.failure

    private fun requests() = http.server.arrivals.map { it.request }

    @Test
    fun theApkComesFromTheConfiguredServerWithTheDeviceSession() {
        http.server.fallback = rangeServer(APK_BYTES)

        val file = runCatching { downloader.download(offer, directory) }.getOrNull()

        assertArrayEquals(APK_BYTES, file?.readBytes())
        assertEquals("${offer.sha256.hex}.apk", file?.name)
        assertEquals("/api/agent-releases/packages/devicecloud-1.1.0.apk", requests().single().path)
        assertEquals("Bearer access-1", requests().single().getHeader("Authorization"))
    }

    @Test
    fun aCutDownloadKeepsThePartAndIsResumedWithRange() {
        http.server.fallback = { bytesResponse(APK_BYTES).setSocketPolicy(SocketPolicy.DISCONNECT_DURING_RESPONSE_BODY) }

        assertEquals(UpdateFailure.Network, failure())
        assertEquals(listOf("${offer.sha256.hex}.part"), files())

        val have = File(directory, "${offer.sha256.hex}.part").length()
        http.server.fallback = rangeServer(APK_BYTES)
        val file = runCatching { downloader.download(offer, directory) }.getOrNull()

        assertEquals("bytes=$have-", requests().last().getHeader("Range"))
        assertArrayEquals(APK_BYTES, file?.readBytes())
        assertEquals(listOf("${offer.sha256.hex}.apk"), files())
    }

    @Test
    fun aServerThatIgnoresTheRangeStartsTheFileAgain() {
        directory.mkdirs()
        File(directory, "${offer.sha256.hex}.part").writeBytes(ByteArray(100) { 7 })
        http.server.fallback = { bytesResponse(APK_BYTES) }

        val file = runCatching { downloader.download(offer, directory) }.getOrNull()

        assertArrayEquals(APK_BYTES, file?.readBytes())
    }

    @Test
    fun aRangeThatStartsElsewhereLeavesNothing() {
        directory.mkdirs()
        File(directory, "${offer.sha256.hex}.part").writeBytes(APK_BYTES.copyOf(100))
        http.server.fallback = {
            bytesResponse(APK_BYTES, 206).addHeader("Content-Range", "bytes 0-${APK_BYTES.size - 1}/${APK_BYTES.size}")
        }

        assertEquals(UpdateFailure.Integrity, failure())
        assertEquals(emptyList<String>(), files())
    }

    @Test
    fun otherContentWithTheDeclaredSizeIsRefusedAndDeleted() {
        http.server.fallback = { bytesResponse(ByteArray(APK_BYTES.size)) }

        assertEquals(UpdateFailure.Integrity, failure())
        assertEquals(emptyList<String>(), files())
    }

    @Test
    fun aShorterAnswerIsRefused() {
        // A complete answer (its own Content-Length) with fewer bytes than the catalog says.
        http.server.fallback = { bytesResponse(APK_BYTES.copyOf(1000)) }

        assertEquals(UpdateFailure.Integrity, failure())
        assertFalse(File(directory, "${offer.sha256.hex}.apk").exists())
    }

    @Test
    fun anAnswerLargerThanDeclaredIsRefusedWithoutStoringItAll() {
        http.server.fallback = { bytesResponse(APK_BYTES + ByteArray(1)).removeHeader("Content-Length") }
        var written = 0L
        val counting = ApkDownloader({ http.channel }, open = { file, append ->
            object : FilterOutputStream(file.outputStream()) {
                override fun write(b: ByteArray, off: Int, len: Int) {
                    written += len
                    out.write(b, off, len)
                }
            }
        })

        assertEquals(UpdateFailure.Integrity, failure(counting))
        assertTrue("written $written", written in 0..offer.size)
        assertEquals(emptyList<String>(), files())
    }

    @Test
    fun aRedirectIsNotFollowed() {
        val other = http.newServer()
        other.fallback = rangeServer(APK_BYTES)
        http.server.fallback = {
            okhttp3.mockwebserver.MockResponse().setResponseCode(302).addHeader("Location", other.url + "x.apk")
        }

        assertEquals(UpdateFailure.Network, failure())
        assertEquals(emptyList<Any>(), other.arrivals)
        assertEquals(emptyList<String>(), files())
    }

    @Test
    fun aFullDiskLeavesNothing() {
        http.server.fallback = rangeServer(APK_BYTES)
        val full = ApkDownloader({ http.channel }, open = { file, _ ->
            file.writeBytes(ByteArray(10))
            object : java.io.OutputStream() {
                override fun write(b: Int) = throw IOException("No space left on device")
            }
        })

        assertEquals(UpdateFailure.DiskFull, failure(full))
        assertEquals(emptyList<String>(), files())
    }

    @Test
    fun withoutRoomForTheApkNothingIsAskedFor() {
        val full = ApkDownloader({ http.channel }, freeSpace = { offer.size - 1 })

        assertEquals(UpdateFailure.DiskFull, failure(full))
        assertEquals(emptyList<Any>(), http.server.arrivals)
    }

    @Test
    fun aVerifiedFileIsNotDownloadedAgainAndAChangedOneIs() {
        http.server.fallback = rangeServer(APK_BYTES)
        val file = runCatching { downloader.download(offer, directory) }.getOrNull()
        runCatching { downloader.download(offer, directory) }
        assertEquals(1, requests().size)

        file?.writeBytes(ByteArray(APK_BYTES.size))
        runCatching { downloader.download(offer, directory) }

        assertEquals(2, requests().size)
        assertArrayEquals(APK_BYTES, file?.readBytes())
    }

    @Test
    fun matchingNeedsTheSizeAndTheHash() {
        val file = temporary.newFile()
        file.writeBytes(APK_BYTES)

        assertTrue(ApkDownloader.matches(file, offer))
        assertFalse(ApkDownloader.matches(file, offer.copy(size = offer.size - 1)))
        assertFalse(ApkDownloader.matches(file, offer.copy(sha256 = hashOf(ByteArray(1)))))
    }
}
