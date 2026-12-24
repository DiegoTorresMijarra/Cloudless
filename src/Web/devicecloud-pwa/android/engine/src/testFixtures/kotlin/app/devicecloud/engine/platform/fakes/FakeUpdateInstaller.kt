package app.devicecloud.engine.platform.fakes

import app.devicecloud.engine.platform.ApkInspection
import app.devicecloud.engine.platform.ApkUnreadable
import app.devicecloud.engine.platform.InstallLaunch
import app.devicecloud.engine.platform.LocalFile
import app.devicecloud.engine.platform.UpdateInstaller

class FakeUpdateInstaller(private val ownCertificates: Set<String>) : UpdateInstaller {
    private val apks = mutableMapOf<LocalFile, ApkInspection>()
    var unknownSourcesAllowed = false
    val launched = mutableListOf<LocalFile>()

    fun register(file: LocalFile, inspection: ApkInspection) {
        apks[file] = inspection
    }

    override suspend fun inspectApk(file: LocalFile): ApkInspection =
        apks[file] ?: throw ApkUnreadable("Not an APK: ${file.path}")

    override fun ownSigningCertificatesSha256(): Set<String> = ownCertificates

    override suspend fun launchInstall(file: LocalFile): InstallLaunch {
        if (!unknownSourcesAllowed) return InstallLaunch.NeedsUnknownSourcesPermission
        launched += file
        return InstallLaunch.Launched
    }
}
