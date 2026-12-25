package app.devicecloud.backup.platform

import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInfo
import android.content.pm.PackageInstaller
import android.content.pm.PackageManager
import android.content.pm.Signature
import android.os.Build
import app.devicecloud.engine.platform.ApkChanged
import app.devicecloud.engine.platform.ApkInspection
import app.devicecloud.engine.platform.ApkUnreadable
import app.devicecloud.engine.platform.InstallLaunch
import app.devicecloud.engine.platform.LocalFile
import app.devicecloud.engine.platform.UpdateInstaller
import app.devicecloud.engine.protocol.v1.ContentHash
import java.io.File
import java.security.MessageDigest
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/** Inspects the downloaded APK and hands it to `PackageInstaller` (app-android.md §11). */
class AndroidUpdateInstaller(context: Context) : UpdateInstaller {
    private val context = context.applicationContext
    private val packages get() = context.packageManager

    override suspend fun inspectApk(file: LocalFile): ApkInspection = withContext(Dispatchers.IO) {
        val info = packages.getPackageArchiveInfo(file.path, CERTIFICATES)
        val application = info?.applicationInfo
            ?: throw ApkUnreadable("Not an APK that this device can read")
        ApkInspection(info.packageName, info.longVersionCode, application.minSdkVersion, certificates(info))
    }

    override fun ownSigningCertificatesSha256(): Set<String> =
        certificates(packages.getPackageInfo(context.packageName, CERTIFICATES))

    /**
     * The session keeps its own copy, which no one else can write: what is hashed while it is written is
     * what gets installed.
     */
    override suspend fun launchInstall(file: LocalFile, sha256: ContentHash): InstallLaunch =
        withContext(Dispatchers.IO) {
            if (!packages.canRequestPackageInstalls()) return@withContext InstallLaunch.NeedsUnknownSourcesPermission
            val installer = packages.packageInstaller
            // A session of an earlier attempt still holds a copy of its APK.
            installer.mySessions.forEach { runCatching { installer.abandonSession(it.sessionId) } }
            val source = File(file.path)
            val id = installer.createSession(parameters(source.length()))
            var committed = false
            try {
                installer.openSession(id).use { session ->
                    val written = session.openWrite("base.apk", 0, source.length()).use { target ->
                        val digest = MessageDigest.getInstance("SHA-256")
                        source.inputStream().use { input ->
                            val buffer = ByteArray(BUFFER_SIZE)
                            while (true) {
                                val read = input.read(buffer)
                                if (read < 0) break
                                digest.update(buffer, 0, read)
                                target.write(buffer, 0, read)
                            }
                        }
                        session.fsync(target)
                        ContentHash.parse("sha256:" + hex(digest.digest()))
                    }
                    if (written != sha256) throw ApkChanged("The file is not the verified one")
                    session.commit(statusReceiver(id).intentSender)
                    committed = true
                }
            } finally {
                if (!committed) runCatching { installer.abandonSession(id) }
            }
            InstallLaunch.Launched
        }

    private fun parameters(size: Long) =
        PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL).apply {
            setAppPackageName(context.packageName)
            setSize(size)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                setRequireUserAction(PackageInstaller.SessionParams.USER_ACTION_REQUIRED)
            }
        }

    /** Mutable, because the system adds the status to it; explicit, so nobody else receives it. */
    private fun statusReceiver(session: Int): PendingIntent {
        val mutable = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) PendingIntent.FLAG_MUTABLE else 0
        return PendingIntent.getBroadcast(
            context,
            session,
            Intent(context, InstallStatusReceiver::class.java),
            PendingIntent.FLAG_UPDATE_CURRENT or mutable,
        )
    }

    @Suppress("DEPRECATION")
    private fun certificates(info: PackageInfo): Set<String> {
        val signing = info.signingInfo
        return signers(
            signing?.hasMultipleSigners() == true,
            signing?.apkContentsSigners,
            signing?.signingCertificateHistory,
            info.signatures,
        )
    }

    internal companion object {
        private const val BUFFER_SIZE = 64 * 1024

        // Some versions fill no `signingInfo` for a file that is not installed.
        @Suppress("DEPRECATION")
        private const val CERTIFICATES = PackageManager.GET_SIGNING_CERTIFICATES or PackageManager.GET_SIGNATURES

        /** Every signer, or the whole history when there is one signer (§11). */
        fun signers(
            multiple: Boolean,
            contents: Array<Signature>?,
            history: Array<Signature>?,
            legacy: Array<Signature>?,
        ): Set<String> {
            val certificates = (if (multiple) contents else history)?.takeIf { it.isNotEmpty() } ?: legacy
            return certificates.orEmpty()
                .map { hex(MessageDigest.getInstance("SHA-256").digest(it.toByteArray())) }
                .toSet()
        }

        private fun hex(bytes: ByteArray) = bytes.joinToString("") { "%02x".format(it) }
    }
}
