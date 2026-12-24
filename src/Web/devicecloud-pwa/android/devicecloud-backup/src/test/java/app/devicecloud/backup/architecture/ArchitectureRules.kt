package app.devicecloud.backup.architecture

/** A main source file of the plugin. */
data class SourceFile(val path: String, val content: String)

/** Dependency rules of app-android.md §2.2 that the compiler cannot enforce. */
object ArchitectureRules {
    fun webViewImportViolations(sources: List<SourceFile>): List<String> = emptyList()

    fun secretMemberViolations(types: List<Class<*>>): List<String> = emptyList()
}
