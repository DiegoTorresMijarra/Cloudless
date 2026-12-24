package app.devicecloud.engine.http

/** Who is calling, for `DeviceCloud-Agent`. [abi] is the Android name (`arm64-v8a`) or the protocol one (`arm64`). */
data class AgentIdentity(val appVersion: String, val abi: String) {
    val header: String get() = "devicecloud-android/$appVersion (android; $arch)"

    private val arch: String
        get() = when (abi) {
            "armeabi-v7a" -> "arm"
            "arm64-v8a" -> "arm64"
            "x86_64" -> "x64"
            else -> abi
        }
}
