// Q105, app-android.md §2.2: every resolved external dependency of each module must be approved in
// dependency-allowlist.txt. "[:module]" approves it everywhere; "[:module test]" only on test classpaths.
import org.gradle.api.artifacts.component.ModuleComponentIdentifier
import org.gradle.api.artifacts.result.UnresolvedDependencyResult

val checkedModules = listOf(":engine", ":devicecloud-backup", ":app")
val allowlistFile = file("dependency-allowlist.txt")

fun readAllowlist(): Map<String, Set<String>> {
    val sections = mutableMapOf<String, MutableSet<String>>()
    var current: MutableSet<String>? = null
    allowlistFile.readLines().map { it.substringBefore('#').trim() }.filter { it.isNotEmpty() }.forEach { line ->
        if (line.startsWith("[")) {
            current = sections.getOrPut(line.removeSurrounding("[", "]")) { mutableSetOf() }
        } else {
            requireNotNull(current) { "${allowlistFile.name}: $line is outside a [module] section" }.add(line)
        }
    }
    return sections
}

subprojects {
    if (path !in checkedModules) return@subprojects

    val check = tasks.register("checkDependencyAllowlist") {
        group = "verification"
        description = "Fails if a resolved dependency is not in dependency-allowlist.txt."
        doLast {
            val approved = readAllowlist()
            val main = approved[project.path].orEmpty()
            val test = main + approved["${project.path} test"].orEmpty()
            val classpaths = project.configurations.filter {
                it.isCanBeResolved && (it.name.endsWith("CompileClasspath") || it.name.endsWith("RuntimeClasspath") ||
                    it.name == "compileClasspath" || it.name == "runtimeClasspath")
            }
            if (classpaths.isEmpty()) throw GradleException("${project.path}: no classpath to check")

            val violations = sortedSetOf<String>()
            classpaths.forEach { classpath ->
                val result = classpath.incoming.resolutionResult
                result.allDependencies.filterIsInstance<UnresolvedDependencyResult>().forEach {
                    violations += "${project.path}: ${it.attempted.displayName} could not be resolved (${classpath.name})"
                }
                val testScope = classpath.name.contains("test", ignoreCase = true)
                result.allComponents.mapNotNull { it.id as? ModuleComponentIdentifier }.forEach { id ->
                    val dependency = "${id.group}:${id.module}"
                    if (dependency !in (if (testScope) test else main)) {
                        violations += "${project.path}: $dependency is not approved (${classpath.name})"
                    }
                    // The APK uses the org.json of Android (U4): the artifact is compile-only outside tests.
                    if (dependency == "org.json:json" && !testScope && classpath.name.endsWith("untimeClasspath")) {
                        violations += "${project.path}: org.json:json must not be packaged (${classpath.name})"
                    }
                }
            }
            if (violations.isNotEmpty()) {
                throw GradleException(
                    "Dependencies not approved in ${allowlistFile.name} (app-android.md §2.5):\n" +
                        violations.joinToString("\n"),
                )
            }
        }
    }
    tasks.matching { it.name == "check" }.configureEach { dependsOn(check) }
}
