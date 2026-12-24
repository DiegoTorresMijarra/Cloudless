package app.devicecloud.engine.platform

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

class ApkUnreadable(message: String, cause: Throwable? = null) : Exception(message, cause)

enum class InstallLaunch { NeedsUnknownSourcesPermission, Launched }

interface UpdateInstaller {
    /** Throws [ApkUnreadable] when the file is not an APK. */
    suspend fun inspectApk(file: LocalFile): ApkInspection

    fun ownSigningCertificatesSha256(): Set<String>

    suspend fun launchInstall(file: LocalFile): InstallLaunch
}
