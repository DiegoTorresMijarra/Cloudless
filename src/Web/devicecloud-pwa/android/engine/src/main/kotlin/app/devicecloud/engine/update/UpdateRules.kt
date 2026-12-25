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
    fun offer(catalog: AgentReleaseCatalog, installed: InstalledApp): UpdateOffer? = null

    /** The first requirement of §11 that the APK does not meet, or null when it may be installed. */
    fun reject(apk: ApkInspection, installed: InstalledApp): UpdateFailure? = null

    /** SemVer 2.0 precedence; null when either is not a SemVer version. */
    fun compareVersions(left: String, right: String): Int? = null
}
