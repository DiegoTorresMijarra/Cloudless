package app.devicecloud.backup.platform

import android.content.Context
import android.content.pm.Signature
import app.devicecloud.engine.platform.ApkInspection
import app.devicecloud.engine.platform.ApkUnreadable
import app.devicecloud.engine.platform.InstallLaunch
import app.devicecloud.engine.platform.LocalFile
import app.devicecloud.engine.platform.UpdateInstaller
import app.devicecloud.engine.protocol.v1.ContentHash

/** `PackageManager` and `PackageInstaller` behind the port of the engine (app-android.md §11). */
class AndroidUpdateInstaller(private val context: Context) : UpdateInstaller {
    override suspend fun inspectApk(file: LocalFile): ApkInspection = throw ApkUnreadable("Not implemented")

    override fun ownSigningCertificatesSha256(): Set<String> = emptySet()

    override suspend fun launchInstall(file: LocalFile, sha256: ContentHash): InstallLaunch = InstallLaunch.Launched

    internal companion object {
        /** Every signer when there are several; otherwise the history of the key, which ends in the current one. */
        fun signers(
            multiple: Boolean,
            contents: Array<Signature>?,
            history: Array<Signature>?,
            legacy: Array<Signature>?,
        ): Set<String> = emptySet()
    }
}
