package app.devicecloud.engine.update

import app.devicecloud.engine.platform.ApkInspection
import app.devicecloud.engine.protocol.v1.AgentPackage
import app.devicecloud.engine.protocol.v1.AgentReleaseCatalog
import app.devicecloud.engine.protocol.v1.ContentHash
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class UpdateRulesTest {
    private val own = setOf("a1".repeat(32))
    private val installed = InstalledApp("app.devicecloud.android", "1.0.0", 10000, 33, own)
    private val apk = ApkInspection("app.devicecloud.android", 10100, 29, own)
    private val hash = ContentHash.parse("sha256:" + "d4".repeat(32))

    private fun entry(
        product: String = "devicecloud-android",
        os: String = "android",
        kind: String = "apk",
        fileName: String = "devicecloud-1.1.0.apk",
        size: Long = 100,
        versionCode: Long? = 10100,
        minSdk: Int? = 29,
    ) = AgentPackage(product, os, "universal", kind, fileName, size, hash, "/d", "/s", versionCode, minSdk, "AA:BB")

    private fun offer(version: String? = "1.1.0", vararg packages: AgentPackage) =
        UpdateRules.offer(AgentReleaseCatalog(version, null, null, packages.toList(), null), installed)

    @Test
    fun aNewerApkOfThisAppIsOffered() {
        assertEquals(UpdateOffer("1.1.0", 10100, "devicecloud-1.1.0.apk", 100, hash), offer("1.1.0", entry()))
    }

    @Test
    fun aVersionThatIsNotGreaterIsNotOffered() {
        assertNull(offer("1.0.0", entry()))
        assertNull(offer("0.9.0", entry()))
        assertNull(offer(null, entry()))
        assertNull(offer("latest", entry()))
    }

    @Test
    fun aVersionCodeThatIsNotGreaterIsNotOffered() {
        assertNull(offer("1.1.0", entry(versionCode = 10000)))
        assertNull(offer("1.1.0", entry(versionCode = 9999)))
        assertNull(offer("1.1.0", entry(versionCode = null)))
    }

    @Test
    fun otherPackagesOfTheCatalogAreNotOffered() {
        assertNull(offer("1.1.0", entry(product = "devicecloud-agent")))
        assertNull(offer("1.1.0", entry(os = "linux")))
        assertNull(offer("1.1.0", entry(kind = "tarball")))
    }

    @Test
    fun aFileNameWithAPathIsNotOffered() {
        listOf("../devicecloud.apk", "a/b.apk", "a\\b.apk", ".apk", "a%2F.apk", "a?x=.apk", "a.zip").forEach {
            assertNull(it, offer("1.1.0", entry(fileName = it)))
        }
    }

    @Test
    fun aMinSdkAboveTheDeviceAndAnEmptySizeAreNotOffered() {
        assertNull(offer("1.1.0", entry(minSdk = 34)))
        assertNull(offer("1.1.0", entry(size = 0)))
    }

    @Test
    fun anApkThatMeetsEverythingIsNotRejected() {
        assertNull(UpdateRules.reject(apk, installed))
    }

    @Test
    fun anotherPackageNameIsRejected() {
        assertEquals(UpdateFailure.PackageName, UpdateRules.reject(apk.copy(packageName = "app.other"), installed))
    }

    @Test
    fun otherSigningCertificatesAreRejected() {
        val other = "b2".repeat(32)
        listOf(setOf(other), own + other, emptySet()).forEach {
            assertEquals(UpdateFailure.Signature, UpdateRules.reject(apk.copy(signingCertificatesSha256 = it), installed))
        }
        assertEquals(UpdateFailure.Signature, UpdateRules.reject(apk, installed.copy(certificates = emptySet())))
    }

    @Test
    fun aVersionCodeThatIsNotGreaterIsRejected() {
        listOf(10000L, 9999L).forEach {
            assertEquals(UpdateFailure.VersionCode, UpdateRules.reject(apk.copy(versionCode = it), installed))
        }
    }

    @Test
    fun aMinSdkThatTheDeviceDoesNotReachIsRejected() {
        assertEquals(UpdateFailure.MinSdk, UpdateRules.reject(apk.copy(minSdk = 34), installed))
    }

    @Test
    fun versionsCompareBySemVerPrecedence() {
        val ascending = listOf("1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-beta.2", "1.0.0-beta.11", "1.0.0", "1.0.10", "1.2.0", "10.0.0")

        ascending.zipWithNext { a, b -> assertEquals("$a < $b", -1, UpdateRules.compareVersions(a, b)) }
        assertEquals(0, UpdateRules.compareVersions("1.0.0+a", "1.0.0+b"))
        assertNull(UpdateRules.compareVersions("1.0", "1.0.0"))
    }
}
