package app.devicecloud.backup.platform

import java.io.File

/** A folder that another thread creates between the first look at it and `mkdirs`, which then fails. */
class LosingTheCreation(path: String) : File(path) {
    private var looked = false

    override fun isDirectory(): Boolean {
        if (looked) return super.isDirectory()
        looked = true
        return false
    }

    override fun mkdirs(): Boolean {
        super.mkdirs()
        return false
    }
}
