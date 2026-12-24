package app.devicecloud.engine.platform.fakes

import java.io.IOException
import java.time.Instant

/**
 * In-memory shared storage: mountable volumes with folders and files, a media index over them and
 * injectable I/O failures. Paths are `/`-separated and relative to the volume; names compare without
 * case, as on emulated and FAT storage.
 */
class FakeFileSystem {
    fun mount(volume: String) {
    }

    fun unmount(volume: String) {
    }

    fun write(volume: String, path: String, content: ByteArray, mtime: Instant) {
    }

    fun mkdirs(volume: String, path: String) {
    }

    /** Removes a file or a folder with its content. */
    fun delete(volume: String, path: String) {
    }

    fun failContent(volume: String, path: String) {
    }

    fun failListing(volume: String, path: String) {
    }

    fun hideFromIndex(volume: String, path: String) {
    }

    /** New MediaStore version of the volume, with an empty index and no files. */
    fun rebuildMediaStore(volume: String) {
    }
}
