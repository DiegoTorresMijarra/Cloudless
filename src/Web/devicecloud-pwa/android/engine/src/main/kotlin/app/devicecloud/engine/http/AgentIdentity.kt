package app.devicecloud.engine.http

/** Who is calling, for `DeviceCloud-Agent`. [abi] is the Android name (`arm64-v8a`) or the protocol one (`arm64`). */
data class AgentIdentity(val appVersion: String, val abi: String) {
    val header: String get() = ""
}
