package app.devicecloud.engine.platform.fakes

import app.devicecloud.engine.platform.ApkChanged
import app.devicecloud.engine.platform.ApkInspection
import app.devicecloud.engine.platform.ApkUnreadable
import app.devicecloud.engine.platform.InstallLaunch
import app.devicecloud.engine.platform.LocalFile
import app.devicecloud.engine.platform.UpdateInstaller
import app.devicecloud.engine.protocol.v1.ContentHash

class FakeUpdateInstaller(private val ownCertificates: Set<String>) : UpdateInstaller {
    private val apks = mutableMapOf<LocalFile, ApkInspection>()
    var unknownSourcesAllowed = false
    val launched = mutableListOf<LocalFile>()

    /** The hash of what is on a path right now, to refuse a file that changed. */
    var contentOf: (LocalFile) -> ContentHash? = { null }

    fun register(file: LocalFile, inspection: ApkInspection) {
        apks[file] = inspection
    }

    override suspend fun inspectApk(file: LocalFile): ApkInspection =
        apks[file] ?: throw ApkUnreadable("Not an APK: ${file.path}")

    override fun ownSigningCertificatesSha256(): Set<String> = ownCertificates

    override suspend fun launchInstall(file: LocalFile, sha256: ContentHash): InstallLaunch {
        if (!unknownSourcesAllowed) return InstallLaunch.NeedsUnknownSourcesPermission
        if (contentOf(file)?.let { it != sha256 } == true) throw ApkChanged("Changed: ${file.path}")
        launched += file
        return InstallLaunch.Launched
    }
}
