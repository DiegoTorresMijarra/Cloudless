package app.devicecloud.engine.update

import app.devicecloud.engine.http.HttpChannel
import app.devicecloud.engine.protocol.v1.ProtocolException
import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import java.io.OutputStream
import java.security.MessageDigest
import okhttp3.Request

/** Downloads the APK of an offer into private storage through the channel of the engine (§11). */
class ApkDownloader(
    private val channel: () -> HttpChannel,
    private val freeSpace: (File) -> Long = File::getUsableSpace,
    private val open: (File, Boolean) -> OutputStream = { file, append -> FileOutputStream(file, append) },
) {
    /** The file with exactly the declared size and hash; a file already there is checked again. */
    fun download(offer: UpdateOffer, directory: File): File {
        val target = apkFile(offer, directory)
        if (matches(target, offer)) return target
        target.delete()
        directory.mkdirs()
        val part = partFile(offer, directory)
        if (part.length() >= offer.size) part.delete()
        if (freeSpace(directory) < offer.size - part.length()) {
            fail(part, UpdateFailure.DiskFull, "No room for ${offer.size} bytes")
        }
        fetch(offer, part)
        if (!matches(part, offer)) fail(part, UpdateFailure.Integrity, "The file is not the one of the catalog")
        if (!part.renameTo(target)) fail(part, UpdateFailure.DiskFull, "The file could not be stored")
        return target
    }

    /** Appends to [part] what is missing. Only a cut connection leaves it, to be resumed. */
    private fun fetch(offer: UpdateOffer, part: File) {
        val have = part.length()
        val server = channel()
        val request = Request.Builder()
            .url(server.url("api/agent-releases/packages/${offer.fileName}"))
            // The bytes of the file as they are: neither transparent compression nor another length.
            .header("Accept-Encoding", "identity")
        if (have > 0) request.header("Range", "bytes=$have-")
        val response = try {
            server.client.newCall(request.build()).execute()
        } catch (refused: ProtocolException) {
            if (refused.status == 416) part.delete()
            throw UpdateException(UpdateFailure.Network, "The server did not give the file", refused)
        } catch (broken: IOException) {
            throw UpdateException(UpdateFailure.Network, "The server did not give the file", broken)
        }
        response.use {
            val append = when (it.code) {
                200 -> false
                206 -> {
                    if (have == 0L || it.header("Content-Range")?.startsWith("bytes $have-") != true) {
                        fail(part, UpdateFailure.Integrity, "The server resumed somewhere else")
                    }
                    true
                }
                // Redirects are not followed: the file only comes from the configured server.
                else -> fail(part, UpdateFailure.Network, "The server answered ${it.code}")
            }
            var total = if (append) have else 0L
            if (it.body.contentLength() > offer.size - total) tooLarge(part)
            val output = try {
                open(part, append)
            } catch (full: IOException) {
                fail(part, UpdateFailure.DiskFull, "The file could not be written", full)
            }
            try {
                val input = it.body.byteStream()
                val buffer = ByteArray(BUFFER)
                while (true) {
                    val read = try {
                        input.read(buffer)
                    } catch (cut: IOException) {
                        throw UpdateException(UpdateFailure.Network, "The download was cut", cut)
                    }
                    if (read < 0) break
                    total += read
                    if (total > offer.size) tooLarge(part)
                    output.write(buffer, 0, read)
                }
                output.close()
            } catch (full: IOException) {
                fail(part, UpdateFailure.DiskFull, "The file could not be written", full)
            } finally {
                runCatching { output.close() }
            }
        }
    }

    private fun tooLarge(part: File): Nothing = fail(part, UpdateFailure.Integrity, "The file is larger than declared")

    private fun fail(part: File, failure: UpdateFailure, message: String, cause: Throwable? = null): Nothing {
        part.delete()
        throw UpdateException(failure, message, cause)
    }

    companion object {
        private const val BUFFER = 8 * 1024

        fun apkFile(offer: UpdateOffer, directory: File) = File(directory, "${offer.sha256.hex}.apk")

        fun partFile(offer: UpdateOffer, directory: File) = File(directory, "${offer.sha256.hex}.part")

        /** The file has the size and the hash of the offer. */
        fun matches(file: File, offer: UpdateOffer): Boolean {
            if (!file.isFile || file.length() != offer.size) return false
            val digest = MessageDigest.getInstance("SHA-256")
            val buffer = ByteArray(BUFFER)
            file.inputStream().use {
                while (true) {
                    val read = it.read(buffer)
                    if (read < 0) break
                    digest.update(buffer, 0, read)
                }
            }
            return digest.digest().joinToString("") { "%02x".format(it) } == offer.sha256.hex
        }
    }
}
