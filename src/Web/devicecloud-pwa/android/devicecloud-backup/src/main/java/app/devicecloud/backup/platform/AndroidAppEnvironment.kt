package app.devicecloud.backup.platform

import android.content.Context
import android.os.Build
import android.os.Environment
import app.devicecloud.engine.platform.AppEnvironment
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EnginePaths
import java.time.Duration
import java.time.Instant

class AndroidAppEnvironment(
    context: Context,
    override val sdkInt: Int = Build.VERSION.SDK_INT,
    abis: List<String> = Build.SUPPORTED_ABIS.toList(),
    isExternalStorageLegacy: () -> Boolean = Environment::isExternalStorageLegacy,
) : AppEnvironment {
    override val appVersion: String = ""
    override val versionCode: Long = 0
    override val abi: String = ""
    override val paths: EnginePaths = EnginePaths("")
    override val processBootId: String = ""
    override val legacyExternalStorage: Boolean = false
}

class AndroidEngineClock : EngineClock {
    override fun wallNow(): Instant = Instant.EPOCH

    override fun elapsedRealtime(): Duration = Duration.ZERO
}
