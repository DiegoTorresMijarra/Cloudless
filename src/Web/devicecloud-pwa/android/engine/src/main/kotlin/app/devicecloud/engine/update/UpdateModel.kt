package app.devicecloud.engine.update

import app.devicecloud.engine.protocol.v1.ContentHash

/** The APK of the catalog that is newer than the installed app (app-android.md §11). */
data class UpdateOffer(
    val version: String,
    val versionCode: Long,
    val fileName: String,
    val size: Long,
    val sha256: ContentHash,
)

/** Why an update is not installed. [code] is the bridge code (§9); without one, the reason travels in the status. */
enum class UpdateFailure(val reason: String, val code: String?) {
    Integrity("integrity", "update_hash_mismatch"),
    Signature("signature", "update_signature_mismatch"),
    PackageName("package_name", "update_signature_mismatch"),
    VersionCode("version_code", "update_signature_mismatch"),
    MinSdk("min_sdk", "update_signature_mismatch"),
    Unreadable("unreadable", "update_signature_mismatch"),
    Network("network", "network"),
    DiskFull("disk_full", null),
}

class UpdateException(val failure: UpdateFailure, message: String, cause: Throwable? = null) : Exception(message, cause)

/** What `/this-device` shows about the update. */
data class UpdateStatus(
    val installedVersion: String,
    val available: UpdateOffer? = null,
    val downloaded: Boolean = false,
    val failure: UpdateFailure? = null,
)

enum class InstallOutcome { Launched, Cancelled, UnknownSourcesNotAllowed, NotDownloaded }
