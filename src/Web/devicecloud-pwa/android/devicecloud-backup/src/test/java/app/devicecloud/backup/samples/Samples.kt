package app.devicecloud.backup.samples

// Deliberately broken types for the architecture tests. Never shipped.
data class LeakyStatusDto(val state: String, val refreshToken: String)

class LeakyNestedDto {
    data class Inner(val clientSecret: String)
}

class LeakyGetterDto {
    val devicePassword: String get() = ""
}

data class HarmlessStatusDto(val state: String, val pendingFiles: Int)
