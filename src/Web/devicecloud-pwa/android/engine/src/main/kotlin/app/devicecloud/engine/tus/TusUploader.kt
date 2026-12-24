package app.devicecloud.engine.tus

import app.devicecloud.engine.http.ChannelClock
import app.devicecloud.engine.http.HttpChannel
import app.devicecloud.engine.http.SystemChannelClock

/** The tus client of the backup (app-android.md §6.5, protocolo-backup.md §4.8). */
class TusUploader(
    private val channel: HttpChannel,
    private val limiter: BandwidthLimiter = BandwidthLimiter(),
    private val chunkMaxBytes: Long = CHUNK_MAX_BYTES,
    private val clock: ChannelClock = SystemChannelClock,
) {
    /** Blocks until the upload is over. [onLocation] gets the resource as soon as it is known, to resume it later. */
    fun upload(
        request: UploadRequest,
        source: UploadSource,
        stop: StopSignal = StopController(),
        onLocation: (String) -> Unit = {},
    ): UploadOutcome = TODO()

    companion object {
        const val CHUNK_MAX_BYTES = 8L * 1024 * 1024
    }
}
