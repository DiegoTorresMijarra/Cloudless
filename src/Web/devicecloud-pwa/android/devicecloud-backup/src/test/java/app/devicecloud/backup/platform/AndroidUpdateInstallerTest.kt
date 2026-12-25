package app.devicecloud.backup.platform

import android.content.Context
import android.content.Intent
import android.content.pm.ApplicationInfo
import android.content.pm.PackageInfo
import android.content.pm.PackageInstaller
import android.content.pm.Signature
import android.content.pm.SigningInfo
import androidx.test.core.app.ApplicationProvider
import app.devicecloud.engine.platform.ApkChanged
import app.devicecloud.engine.platform.ApkInspection
import app.devicecloud.engine.platform.ApkUnreadable
import app.devicecloud.engine.platform.InstallLaunch
import app.devicecloud.engine.platform.LocalFile
import app.devicecloud.engine.protocol.v1.ContentHash
import java.io.File
import java.security.MessageDigest
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import org.robolectric.shadow.api.Shadow
import org.robolectric.shadows.ShadowSigningInfo

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [29, 33, 36])
class AndroidUpdateInstallerTest {
    @get:Rule val temporary = TemporaryFolder()

    private val context = ApplicationProvider.getApplicationContext<Context>()
    private val packages = shadowOf(context.packageManager)
    private val installer = AndroidUpdateInstaller(context)
    private val own = Signature(byteArrayOf(1, 2, 3))
    private val older = Signature(byteArrayOf(4, 5, 6))
    private val bytes = ByteArray(200_000) { (it * 7).toByte() }
    private val apk by lazy { temporary.newFile("update.apk").apply { writeBytes(bytes) } }

    private fun sha(data: ByteArray) = MessageDigest.getInstance("SHA-256").digest(data).joinToString("") { "%02x".format(it) }

    private val hash get() = ContentHash.parse("sha256:${sha(bytes)}")

    private fun signing(vararg history: Signature): SigningInfo = SigningInfo().also {
        val shadow = Shadow.extract<ShadowSigningInfo>(it)
        shadow.setSignatures(arrayOf(history.last()))
        shadow.setPastSigningCertificates(arrayOf(*history))
    }

    @Suppress("DEPRECATION")
    private fun info(name: String, configure: PackageInfo.() -> Unit) = PackageInfo().apply {
        packageName = name
        longVersionCode = 10100
        applicationInfo = ApplicationInfo().apply {
            packageName = name
            minSdkVersion = 29
        }
        configure()
    }

    private fun archive(configure: PackageInfo.() -> Unit) =
        packages.setPackageArchiveInfo(apk.path, info("app.devicecloud.android", configure))

    private fun inspect(file: File = apk) = runBlocking { installer.inspectApk(LocalFile(file.path)) }

    private fun launch(sha256: ContentHash = hash) = runBlocking { installer.launchInstall(LocalFile(apk.path), sha256) }

    private val sessions get() = context.packageManager.packageInstaller.mySessions

    @Before
    fun allowInstalls() = packages.setCanRequestPackageInstalls(true)

    @Test
    fun inspectionReadsPackageVersionMinSdkAndCertificates() {
        archive { signingInfo = signing(own) }

        assertEquals(
            ApkInspection("app.devicecloud.android", 10100, 29, setOf(sha(own.toByteArray()))),
            runCatching { inspect() }.getOrNull(),
        )
    }

    @Test
    @Suppress("DEPRECATION")
    fun withoutSigningInfoTheLegacySignaturesAreRead() {
        archive { signatures = arrayOf(own) }

        assertEquals(setOf(sha(own.toByteArray())), runCatching { inspect().signingCertificatesSha256 }.getOrNull())
    }

    @Test
    fun aFileThatIsNotAnApkIsUnreadable() {
        val junk = temporary.newFile("junk.apk").apply { writeText("not an apk") }
        archive { signingInfo = signing(own) }

        assertTrue(runCatching { inspect(junk) }.exceptionOrNull() is ApkUnreadable)
        // The one that is an APK is read, so that the refusal above means something.
        assertTrue(runCatching { inspect() }.isSuccess)
    }

    @Test
    fun severalSignersCountAllAndARotatedKeyItsHistory() {
        val a = sha(own.toByteArray())
        val b = sha(older.toByteArray())

        assertEquals(
            listOf(setOf(a, b), setOf(b, a), setOf(a)),
            listOf(
                AndroidUpdateInstaller.signers(true, arrayOf(own, older), null, null),
                AndroidUpdateInstaller.signers(false, arrayOf(own), arrayOf(older, own), null),
                AndroidUpdateInstaller.signers(false, null, null, arrayOf(own)),
            ),
        )
    }

    @Test
    fun ownCertificatesAreThoseOfTheInstalledApp() {
        packages.installPackage(info(context.packageName) { signingInfo = signing(own) })

        assertEquals(setOf(sha(own.toByteArray())), installer.ownSigningCertificatesSha256())
    }

    @Test
    fun withoutThePermissionForUnknownSourcesNoSessionIsOpened() {
        packages.setCanRequestPackageInstalls(false)

        assertEquals(InstallLaunch.NeedsUnknownSourcesPermission, launch())
        assertEquals(0, sessions.size)
    }

    @Test
    fun theVerifiedFileIsCommittedToASessionThatReportsToTheReceiver() {
        assertEquals(InstallLaunch.Launched, launch())
        assertEquals(1, sessions.size)

        val shadow = shadowOf(context.packageManager.packageInstaller)
        shadow.setSessionSucceeds(sessions.single().sessionId)

        val sent = shadowOf(ApplicationProvider.getApplicationContext<android.app.Application>()).broadcastIntents
        // Every report of the session goes to our receiver, and to nobody else.
        assertEquals(setOf(InstallStatusReceiver::class.java.name), sent.map { it.component?.className }.toSet())
    }

    @Test
    fun aFileThatIsNotTheVerifiedOneIsNotCommitted() {
        val failure = runCatching { launch(ContentHash.parse("sha256:" + "0".repeat(64))) }.exceptionOrNull()

        assertTrue("expected ApkChanged but was $failure", failure is ApkChanged)
        assertEquals(0, sessions.size)
    }

    @Test
    fun sessionsLeftByAnEarlierAttemptAreAbandoned() {
        val packageInstaller = context.packageManager.packageInstaller
        val stale = packageInstaller.createSession(PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL))

        launch()

        assertEquals(1, sessions.size)
        assertTrue(sessions.none { it.sessionId == stale })
    }
}
