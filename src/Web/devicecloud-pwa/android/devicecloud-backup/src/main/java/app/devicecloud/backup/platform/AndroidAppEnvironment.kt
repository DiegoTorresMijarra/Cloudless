package app.devicecloud.backup.platform

import android.content.Context
import android.os.Build
import android.os.Environment
import android.os.SystemClock
import app.devicecloud.engine.platform.AppEnvironment
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EnginePaths
import java.time.Duration
import java.time.Instant
import java.util.UUID

class AndroidAppEnvironment(
    context: Context,
    override val sdkInt: Int = Build.VERSION.SDK_INT,
    abis: List<String> = Build.SUPPORTED_ABIS.toList(),
    isExternalStorageLegacy: () -> Boolean = Environment::isExternalStorageLegacy,
) : AppEnvironment {
    // The flags object that replaces this overload needs API 33.
    @Suppress("DEPRECATION")
    private val installed = context.packageManager.getPackageInfo(context.packageName, 0)

    override val appVersion: String = installed.versionName.orEmpty()
    override val versionCode: Long = installed.longVersionCode
    override val abi: String = protocolAbi(abis.firstOrNull().orEmpty())
    override val paths: EnginePaths = EnginePaths(context.noBackupFilesDir.path)
    override val processBootId: String get() = bootId

    /** Only API 29 has the legacy mode (§4.6). */
    override val legacyExternalStorage: Boolean = sdkInt == Build.VERSION_CODES.Q && isExternalStorageLegacy()

    private fun protocolAbi(abi: String) = when (abi) {
        "arm64-v8a" -> "arm64"
        "x86_64" -> "x64"
        "armeabi-v7a", "armeabi" -> "arm"
        else -> abi
    }

    private companion object {
        /** One for each start of the process (§7.6). */
        val bootId = UUID.randomUUID().toString()
    }
}

class AndroidEngineClock : EngineClock {
    override fun wallNow(): Instant = Instant.now()

    /** Since boot, counting the time asleep. */
    override fun elapsedRealtime(): Duration = Duration.ofMillis(SystemClock.elapsedRealtime())
}
