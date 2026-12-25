package app.devicecloud.backup.platform

import android.content.Context
import android.content.Intent
import android.net.Uri
import java.time.Instant

/** Persisted read permissions of the SAF sources that the picker chooses. */
class SafPermissions(context: Context) {
    private val resolver = context.applicationContext.contentResolver

    /** Keeps the read permission that the picker has just granted for [uri]. */
    fun take(uri: Uri) = resolver.takePersistableUriPermission(uri, Intent.FLAG_GRANT_READ_URI_PERMISSION)

    /**
     * Releases every persisted permission whose URI no source uses, so that the system limit is not
     * reached. [inUse] has the `clientPath` of the sources of every Job and of a choice not saved yet:
     * when they are not all known, this must not be called. A permission persisted since [persistedBefore]
     * stays: it may be of a choice that is not saved yet.
     */
    fun releaseUnused(inUse: Set<String>, persistedBefore: Instant = Instant.MAX) {
        for (permission in resolver.persistedUriPermissions.toList()) {
            if (permission.uri.toString() in inUse) continue
            if (!Instant.ofEpochMilli(permission.persistedTime).isBefore(persistedBefore)) continue
            var flags = 0
            if (permission.isReadPermission) flags = flags or Intent.FLAG_GRANT_READ_URI_PERMISSION
            if (permission.isWritePermission) flags = flags or Intent.FLAG_GRANT_WRITE_URI_PERMISSION
            resolver.releasePersistableUriPermission(permission.uri, flags)
        }
    }
}
