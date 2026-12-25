package app.devicecloud.backup.platform

import android.content.Context

internal class AndroidMediaPlatform(private val context: Context) : MediaPlatform {
    override fun access(): MediaAccess = MediaAccess.Denied

    override fun volumes(): Set<String> = emptySet()

    override fun version(volume: String): String = ""

    override fun directFileAccess(): Boolean = false

    override fun media(volume: String): MediaRows? = null

    override fun folderRows(volume: String, folder: String): MediaRows? = null

    override fun list(volume: String, folder: String): List<String>? = null

    override fun isDirectory(volume: String, path: String): Boolean = false

    override fun open(volume: String, id: Long): OpenedMedia = throw java.io.IOException("Skeleton")
}
