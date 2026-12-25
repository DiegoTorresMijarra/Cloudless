package app.devicecloud.backup.architecture

import app.devicecloud.backup.bridge.DeviceCloudBackupPlugin
import app.devicecloud.backup.samples.HarmlessStatusDto
import app.devicecloud.backup.samples.LeakyGetterDto
import app.devicecloud.backup.samples.LeakyNestedDto
import app.devicecloud.backup.samples.LeakyStatusDto
import java.io.File
import java.util.jar.JarFile
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class ArchitectureRulesTest {
    @Test
    fun onlyTheBridgePackageKnowsCapacitorAndWebView() {
        val sources = mainSources()

        assertTrue("no sources found", sources.any { it.path.endsWith("DeviceCloudBackupPlugin.kt") })
        assertEquals(emptyList<String>(), ArchitectureRules.webViewImportViolations(sources))
    }

    @Test
    fun rejectsCapacitorImportInPlatform() {
        assertImportViolation("import com.getcapacitor.Plugin", "com.getcapacitor.Plugin")
    }

    @Test
    fun rejectsWebViewImportInPlatform() {
        assertImportViolation("import android.webkit.WebView", "android.webkit.WebView")
    }

    @Test
    fun rejectsWildcardWebkitImportInPlatform() {
        assertImportViolation("import android.webkit.*", "android.webkit.*")
    }

    @Test
    fun rejectsAndroidxWebkitImportInPlatform() {
        assertImportViolation("import androidx.webkit.WebViewCompat", "androidx.webkit.WebViewCompat")
    }

    @Test
    fun rejectsFullyQualifiedUseWithoutImport() {
        assertImportViolation("val view: android.webkit.WebView? = null", "android.webkit.WebView")
    }

    @Test
    fun acceptsTheBridgePackageAndHarmlessImports() {
        val sources = listOf(
            SourceFile("bridge/A.kt", "package app.devicecloud.backup.bridge\nimport com.getcapacitor.Plugin\n"),
            SourceFile("platform/B.kt", "package app.devicecloud.backup.platform\nimport android.webkit.MimeTypeMap\n"),
            SourceFile("platform/C.kt", "package app.devicecloud.backup.platform\n// not com.getcapacitor.Plugin\n/* nor android.webkit.WebView */\n"),
        )

        assertEquals(emptyList<String>(), ArchitectureRules.webViewImportViolations(sources))
    }

    @Test
    fun bridgeTypesExposeNoSecrets() {
        val types = bridgeTypes()

        assertTrue("bridge types not found", DeviceCloudBackupPlugin::class.java in types)
        assertEquals(emptyList<String>(), ArchitectureRules.secretMemberViolations(types))
    }

    @Test
    fun rejectsSecretFieldNamingIt() {
        assertSecretViolation(LeakyStatusDto::class.java, "refreshToken")
    }

    @Test
    fun rejectsSecretFieldInNestedType() {
        assertSecretViolation(LeakyNestedDto.Inner::class.java, "clientSecret")
    }

    @Test
    fun rejectsSecretGetterWithoutField() {
        assertSecretViolation(LeakyGetterDto::class.java, "getDevicePassword")
    }

    @Test
    fun acceptsDtoWithoutSecrets() {
        assertEquals(
            emptyList<String>(),
            ArchitectureRules.secretMemberViolations(listOf(HarmlessStatusDto::class.java)),
        )
    }

    private fun assertImportViolation(line: String, expected: String) {
        val source = SourceFile("platform/Bad.kt", "package app.devicecloud.backup.platform\n$line\n")

        val violations = ArchitectureRules.webViewImportViolations(listOf(source))

        assertTrue("expected $expected in $violations", violations.any { "platform/Bad.kt" in it && expected in it })
    }

    private fun assertSecretViolation(type: Class<*>, member: String) {
        val violations = ArchitectureRules.secretMemberViolations(listOf(type))

        assertTrue("expected $member in $violations", violations.any { member in it })
    }

    // Gradle runs unit tests with the module directory as working directory.
    private fun mainSources(): List<SourceFile> =
        File("src/main").walkTopDown()
            .filter { it.extension == "kt" || it.extension == "java" }
            .map { SourceFile(it.invariantSeparatorsPath, it.readText()) }
            .toList()

    /** Every compiled class of the bridge package, from the directory or jar that holds the plugin. */
    private fun bridgeTypes(): List<Class<*>> {
        val location = File(DeviceCloudBackupPlugin::class.java.protectionDomain!!.codeSource.location.toURI())
        val prefix = "app/devicecloud/backup/bridge/"
        val entries = if (location.isDirectory) {
            location.walkTopDown().map { it.relativeTo(location).invariantSeparatorsPath }.toList()
        } else {
            JarFile(location).use { jar -> jar.entries().toList().map { it.name } }
        }
        val loader = javaClass.classLoader
        return entries
            .filter { it.startsWith(prefix) && it.endsWith(".class") && !it.endsWith("Test.class") }
            .map { Class.forName(it.removeSuffix(".class").replace('/', '.'), false, loader) }
    }
}
