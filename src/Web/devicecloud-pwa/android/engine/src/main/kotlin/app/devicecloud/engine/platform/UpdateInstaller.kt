package app.devicecloud.engine.platform

import app.devicecloud.engine.protocol.v1.ContentHash

data class LocalFile(val path: String)

/**
 * @property signingCertificatesSha256 lowercase hex SHA-256 of the DER of every signer, or of the
 * whole history when the signing key was rotated (§11).
 */
data class ApkInspection(
    val packageName: String,
    val versionCode: Long,
    val minSdk: Int,
    val signingCertificatesSha256: Set<String>,
)

/** The bytes about to be installed are not the verified ones: nothing is committed. */
class ApkChanged(message: String) : Exception(message)

class ApkUnreadable(message: String, cause: Throwable? = null) : Exception(message, cause)

enum class InstallLaunch { NeedsUnknownSourcesPermission, Launched }

interface UpdateInstaller {
    /** Throws [ApkUnreadable] when the file is not an APK. */
    suspend fun inspectApk(file: LocalFile): ApkInspection

    fun ownSigningCertificatesSha256(): Set<String>

    suspend fun launchInstall(file: LocalFile, sha256: ContentHash): InstallLaunch
}
