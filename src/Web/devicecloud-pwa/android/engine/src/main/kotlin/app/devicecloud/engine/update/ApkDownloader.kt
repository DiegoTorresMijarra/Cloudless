package app.devicecloud.engine.update

import app.devicecloud.engine.http.HttpChannel
import java.io.File
import java.io.FileOutputStream
import java.io.OutputStream

/** Downloads the APK of an offer into private storage through the channel of the engine (§11). */
class ApkDownloader(
    private val channel: () -> HttpChannel,
    private val freeSpace: (File) -> Long = File::getUsableSpace,
    private val open: (File, Boolean) -> OutputStream = { file, append -> FileOutputStream(file, append) },
) {
    /** The file with exactly the declared size and hash; a file already there is checked again. */
    fun download(offer: UpdateOffer, directory: File): File = throw UpdateException(UpdateFailure.Network, "Not implemented")

    companion object {
        fun apkFile(offer: UpdateOffer, directory: File) = File(directory, "${offer.sha256.hex}.apk")

        fun partFile(offer: UpdateOffer, directory: File) = File(directory, "${offer.sha256.hex}.part")

        /** The file has the size and the hash of the offer. */
        fun matches(file: File, offer: UpdateOffer): Boolean = false
    }
}
