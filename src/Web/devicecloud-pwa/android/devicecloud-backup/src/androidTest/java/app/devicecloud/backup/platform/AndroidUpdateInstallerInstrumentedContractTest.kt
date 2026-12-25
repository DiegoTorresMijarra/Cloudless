package app.devicecloud.backup.platform

import android.content.Context
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import app.devicecloud.engine.platform.ApkInspection
import app.devicecloud.engine.platform.LocalFile
import app.devicecloud.engine.platform.UpdateInstaller
import app.devicecloud.engine.platform.contract.ApkSample
import app.devicecloud.engine.platform.contract.InstallerCapability
import app.devicecloud.engine.platform.contract.UpdateInstallerContract
import app.devicecloud.engine.platform.contract.UpdateInstallerHarness
import app.devicecloud.engine.protocol.v1.ContentHash
import java.io.File
import java.security.MessageDigest
import org.junit.runner.RunWith

/**
 * The contract of `UpdateInstaller` with the real `PackageManager`. The APK of the tests is the app signed
 * like itself; the one signed by another key is the framework of the device, so no key is in the repository.
 */
@RunWith(AndroidJUnit4::class)
class AndroidUpdateInstallerInstrumentedContractTest : UpdateInstallerContract() {
    override fun newHarness(): UpdateInstallerHarness = object : UpdateInstallerHarness() {
        private val context: Context = ApplicationProvider.getApplicationContext()
        override val installer: UpdateInstaller = AndroidUpdateInstaller(context)

        override val unsupported = mapOf(
            InstallerCapability.ToggleUnknownSources to
                "Taking the permission back kills the process under test; the Robolectric tests cover it",
        )

        override fun ownSignedApk(): ApkSample {
            val info = context.packageManager.getPackageInfo(context.packageName, 0)
            val application = context.applicationInfo
            return ApkSample(
                LocalFile(application.sourceDir),
                ApkInspection(
                    context.packageName,
                    info.longVersionCode,
                    application.minSdkVersion,
                    installer.ownSigningCertificatesSha256(),
                ),
            )
        }

        override fun otherSignerApk(): ApkSample = ApkSample(
            LocalFile("/system/framework/framework-res.apk"),
            ApkInspection("android", 0, 0, emptySet()),
        )

        override fun hashOf(file: LocalFile): ContentHash {
            val digest = MessageDigest.getInstance("SHA-256").digest(File(file.path).readBytes())
            return ContentHash.parse("sha256:" + digest.joinToString("") { "%02x".format(it) })
        }

        override fun notAnApk(): LocalFile =
            LocalFile(File(context.cacheDir, "not-an.apk").apply { writeText("not an apk") }.path)
    }
}
