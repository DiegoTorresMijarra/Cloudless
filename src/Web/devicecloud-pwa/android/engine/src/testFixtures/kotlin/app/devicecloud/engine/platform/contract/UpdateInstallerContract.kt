package app.devicecloud.engine.platform.contract

import app.devicecloud.engine.platform.ApkChanged
import app.devicecloud.engine.platform.ApkInspection
import app.devicecloud.engine.platform.ApkUnreadable
import app.devicecloud.engine.platform.InstallLaunch
import app.devicecloud.engine.platform.LocalFile
import app.devicecloud.engine.platform.UpdateInstaller
import app.devicecloud.engine.protocol.v1.ContentHash
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test

enum class InstallerCapability { OtherSigner, ToggleUnknownSources }

/** An APK file and what its inspection must give. */
data class ApkSample(val file: LocalFile, val expected: ApkInspection)

abstract class UpdateInstallerHarness {
    abstract val installer: UpdateInstaller

    open val unsupported: Map<InstallerCapability, String> get() = emptyMap()

    /** A readable APK signed like the installed app. */
    abstract fun ownSignedApk(): ApkSample

    /** The hash of the bytes of [file]. */
    abstract fun hashOf(file: LocalFile): ContentHash

    /** A file that is not an APK. */
    abstract fun notAnApk(): LocalFile

    open fun otherSignerApk(): ApkSample = notDeclared()

    /** Whether the system lets the app request package installs. */
    open fun allowUnknownSources(allowed: Boolean): Unit = notDeclared()

    private fun notDeclared(): Nothing = error("Declare the capability in `unsupported` or implement it")
}

abstract class UpdateInstallerContract {
    protected abstract fun newHarness(): UpdateInstallerHarness

    private lateinit var harness: UpdateInstallerHarness

    @Before
    fun createHarness() {
        harness = newHarness()
    }

    private fun need(capability: InstallerCapability) = requireSimulable(harness.unsupported, capability)

    private fun inspect(file: LocalFile) = runBlocking { harness.installer.inspectApk(file) }

    private fun install(file: LocalFile, sha256: ContentHash = harness.hashOf(file)) =
        runBlocking { harness.installer.launchInstall(file, sha256) }

    @Test
    fun everySkippedCapabilityHasAReason() {
        harness.unsupported.forEach { (capability, reason) ->
            assertTrue("$capability without reason", reason.isNotBlank())
        }
    }

    @Test
    fun inspectionGivesPackageVersionMinSdkAndCertificates() {
        val sample = harness.ownSignedApk()

        assertEquals(sample.expected, inspect(sample.file))
    }

    @Test
    fun ownCertificatesAreSha256InLowercaseHexAndSignTheOwnApk() {
        val own = harness.installer.ownSigningCertificatesSha256()

        assertTrue("no certificates", own.isNotEmpty())
        own.forEach { assertTrue(it, it.matches(Regex("[0-9a-f]{64}"))) }
        assertEquals(own, inspect(harness.ownSignedApk().file).signingCertificatesSha256)
    }

    @Test
    fun otherSignerHasOtherCertificates() {
        need(InstallerCapability.OtherSigner)
        val sample = harness.otherSignerApk()

        assertNotEquals(
            harness.installer.ownSigningCertificatesSha256(),
            inspect(sample.file).signingCertificatesSha256,
        )
    }

    @Test
    fun fileThatIsNotAnApkIsUnreadable() {
        val failure = runCatching { inspect(harness.notAnApk()) }.exceptionOrNull()

        assertTrue("expected ApkUnreadable but was $failure", failure is ApkUnreadable)
    }

    @Test
    fun installNeedsThePermissionForUnknownSources() {
        need(InstallerCapability.ToggleUnknownSources)
        val file = harness.ownSignedApk().file
        harness.allowUnknownSources(false)
        assertEquals(InstallLaunch.NeedsUnknownSourcesPermission, install(file))

        harness.allowUnknownSources(true)

        assertEquals(InstallLaunch.Launched, install(file))
    }

    @Test
    fun aFileThatDoesNotMatchTheVerifiedHashIsNotInstalled() {
        need(InstallerCapability.ToggleUnknownSources)
        harness.allowUnknownSources(true)
        val file = harness.ownSignedApk().file

        val failure = runCatching { install(file, ContentHash.parse("sha256:" + "0".repeat(64))) }.exceptionOrNull()

        assertTrue("expected ApkChanged but was $failure", failure is ApkChanged)
    }
}
