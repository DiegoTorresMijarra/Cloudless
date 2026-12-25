package app.devicecloud.engine.update

import app.devicecloud.engine.platform.ApkInspection
import app.devicecloud.engine.protocol.v1.AgentReleaseCatalog

/** The installed app, the only reference for what an update may be: never what the server says. */
data class InstalledApp(
    val packageName: String,
    val version: String,
    val versionCode: Long,
    val sdkInt: Int,
    val certificates: Set<String>,
)

object UpdateRules {
    /** A plain name: it goes into a URL path and must not reach anywhere else. */
    private val FILE_NAME = Regex("[A-Za-z0-9][A-Za-z0-9._-]*\\.apk")

    private val SEMVER = Regex(
        "(0|[1-9]\\d*)\\.(0|[1-9]\\d*)\\.(0|[1-9]\\d*)(?:-([0-9A-Za-z.-]+))?(?:\\+[0-9A-Za-z.-]+)?",
    )

    fun offer(catalog: AgentReleaseCatalog, installed: InstalledApp): UpdateOffer? {
        val version = catalog.version ?: return null
        if (compareVersions(version, installed.version) != 1) return null
        return catalog.packages.asSequence()
            .filter { it.product == "devicecloud-android" && it.os == "android" && it.kind == "apk" }
            .filter { FILE_NAME.matches(it.fileName) && it.size > 0 }
            .filter { (it.androidMinSdk ?: 0) <= installed.sdkInt }
            .mapNotNull { entry ->
                val code = entry.androidVersionCode?.takeIf { it > installed.versionCode } ?: return@mapNotNull null
                UpdateOffer(version, code, entry.fileName, entry.size, entry.sha256)
            }
            .firstOrNull()
    }

    /** The first requirement of §11 that the APK does not meet, or null when it may be installed. */
    fun reject(apk: ApkInspection, installed: InstalledApp): UpdateFailure? = when {
        apk.packageName != installed.packageName -> UpdateFailure.PackageName
        installed.certificates.isEmpty() || apk.signingCertificatesSha256 != installed.certificates -> UpdateFailure.Signature
        apk.versionCode <= installed.versionCode -> UpdateFailure.VersionCode
        apk.minSdk > installed.sdkInt -> UpdateFailure.MinSdk
        else -> null
    }

    /** SemVer 2.0 precedence; null when either is not a SemVer version. */
    fun compareVersions(left: String, right: String): Int? {
        val a = SEMVER.matchEntire(left) ?: return null
        val b = SEMVER.matchEntire(right) ?: return null
        for (index in 1..3) {
            val core = compareNumbers(a.groupValues[index], b.groupValues[index])
            if (core != 0) return core
        }
        return comparePreReleases(a.groupValues[4], b.groupValues[4])
    }

    /** Digits without leading zeros: the longer is the larger. */
    private fun compareNumbers(left: String, right: String): Int =
        (if (left.length != right.length) left.length.compareTo(right.length) else left.compareTo(right)).coerceIn(-1, 1)

    /** A release is greater than any of its pre-releases. */
    private fun comparePreReleases(left: String, right: String): Int {
        if (left.isEmpty() || right.isEmpty()) return right.length.coerceAtMost(1) - left.length.coerceAtMost(1)
        val a = left.split('.')
        val b = right.split('.')
        for (index in 0 until minOf(a.size, b.size)) {
            val numeric = a[index].all(Char::isDigit)
            val result = when {
                numeric && b[index].all(Char::isDigit) -> compareNumbers(a[index], b[index])
                numeric -> -1
                b[index].all(Char::isDigit) -> 1
                else -> a[index].compareTo(b[index]).coerceIn(-1, 1)
            }
            if (result != 0) return result
        }
        return a.size.compareTo(b.size)
    }
}
