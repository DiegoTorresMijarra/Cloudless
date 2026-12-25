package app.devicecloud.backup.architecture

/** A main source file of the plugin. */
data class SourceFile(val path: String, val content: String)

/** Dependency rules of app-android.md §2.2 that the compiler cannot enforce. */
object ArchitectureRules {
    private const val BRIDGE_PACKAGE = "app.devicecloud.backup.bridge"

    private val packageDeclaration = Regex("""(?m)^\s*package\s+([\w.]+)""")
    private val comment = Regex("""/\*.*?\*/|//[^\n]*""", RegexOption.DOT_MATCHES_ALL)

    // Imports and fully qualified uses alike. Other android.webkit types (MimeTypeMap) are not a WebView.
    private val forbiddenReference =
        Regex("""\b(com\.getcapacitor\.[\w.]+|android\.webkit\.(?:Web\w*|\*)|androidx\.webkit\.[\w.*]+)""")

    private val secretWords = listOf("token", "refresh", "credential", "secret", "password")

    fun webViewImportViolations(sources: List<SourceFile>): List<String> =
        sources.flatMap { source ->
            val code = source.content.replace(comment, " ")
            val declared = packageDeclaration.find(code)?.groupValues?.get(1).orEmpty()
            if (declared == BRIDGE_PACKAGE || declared.startsWith("$BRIDGE_PACKAGE.")) {
                emptyList()
            } else {
                forbiddenReference.findAll(code)
                    .map { "${source.path}: ${it.value} (only $BRIDGE_PACKAGE may use it)" }
                    .distinct()
                    .toList()
            }
        }

    fun secretMemberViolations(types: List<Class<*>>): List<String> =
        types.flatMap { type ->
            val fields = type.declaredFields.map { it.name }
            val getters = type.declaredMethods
                .filter { it.parameterCount == 0 && (it.name.startsWith("get") || it.name.startsWith("is")) }
                .map { it.name }
            (fields + getters)
                .filter { member -> secretWords.any { member.contains(it, ignoreCase = true) } }
                .map { "${type.name}: $it must not cross the bridge (ADR-0033)" }
        }
}
