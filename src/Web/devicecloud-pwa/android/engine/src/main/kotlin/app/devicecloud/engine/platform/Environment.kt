package app.devicecloud.engine.platform

import java.time.Duration
import java.time.Instant

/** Folders of §5.1, all below the not-backed-up folder of the app. */
data class EnginePaths(val noBackupDir: String) {
    val stateDatabase: String get() = "$noBackupDir/engine/state.db"
    val credentialDirectory: String get() = "$noBackupDir/credential"
    val updatesDirectory: String get() = "$noBackupDir/updates"
    val logsDirectory: String get() = "$noBackupDir/logs"
}

interface AppEnvironment {
    val appVersion: String
    val versionCode: Long
    val abi: String
    val sdkInt: Int
    val paths: EnginePaths

    /** Random for every start of the process (§7.6). */
    val processBootId: String

    /** API 29 with `requestLegacyExternalStorage` in effect (§4.6). */
    val legacyExternalStorage: Boolean
}

interface EngineClock {
    fun wallNow(): Instant

    /** Monotonic, counting the time asleep. */
    fun elapsedRealtime(): Duration
}
