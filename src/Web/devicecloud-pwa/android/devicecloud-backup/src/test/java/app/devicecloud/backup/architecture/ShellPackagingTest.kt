package app.devicecloud.backup.architecture

import app.devicecloud.backup.bridge.LockedSystemBarsPlugin
import app.devicecloud.backup.bridge.LockedWebViewPlugin
import app.devicecloud.backup.platform.ShellRoute
import com.getcapacitor.annotation.CapacitorPlugin
import java.io.File
import javax.xml.parsers.DocumentBuilderFactory
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.w3c.dom.Element

/** The manifest, resources and Capacitor settings of the app (app-android.md §3 and §14). */
@RunWith(RobolectricTestRunner::class)
class ShellPackagingTest {
    private val android = "http://schemas.android.com/apk/res/android"

    private fun xml(path: String): Element? = File("../app/src/$path").takeIf { it.isFile }?.let {
        DocumentBuilderFactory.newInstance().apply { isNamespaceAware = true }
            .newDocumentBuilder().parse(it).documentElement
    }

    private fun Element?.all(tag: String): List<Element> {
        val nodes = this?.getElementsByTagName(tag) ?: return emptyList()
        return (0 until nodes.length).map { nodes.item(it) as Element }
    }

    @Test
    fun theManifestKeepsDataOutOfBackups() {
        val application = xml("main/AndroidManifest.xml").all("application").single()

        assertEquals(
            listOf("false", "false", "@xml/data_extraction_rules", "@xml/network_security_config", "true"),
            listOf("allowBackup", "fullBackupContent", "dataExtractionRules", "networkSecurityConfig", "requestLegacyExternalStorage")
                .map { application.getAttributeNS(android, it) },
        )
    }

    @Test
    fun dataExtractionRulesExcludeEveryDomainFromBothTransfers() {
        val rules = xml("main/res/xml/data_extraction_rules.xml")
        val domains = setOf(
            "root", "file", "database", "sharedpref", "external",
            "device_root", "device_file", "device_database", "device_sharedpref",
        )

        assertEquals(
            listOf(domains, domains),
            listOf("cloud-backup", "device-transfer").map { section ->
                rules.all(section).flatMap { it.all("exclude") }
                    .filter { it.getAttribute("path") == "." }
                    .map { it.getAttribute("domain") }
                    .toSet()
            },
        )
        assertEquals(emptyList<Element>(), rules.all("include"))
    }

    @Test
    fun releaseTrustsSystemAndUserAuthoritiesWithoutCleartext() {
        val config = xml("main/res/xml/network_security_config.xml")

        assertEquals(listOf("false"), config.all("base-config").map { it.getAttribute("cleartextTrafficPermitted") })
        assertEquals(listOf("system", "user"), config.all("certificates").map { it.getAttribute("src") })
        assertEquals(emptyList<Element>(), config.all("domain-config"))
    }

    @Test
    fun debugAllowsCleartextOnlyToLoopback() {
        val config = xml("debug/res/xml/network_security_config.xml")

        assertEquals(listOf("false"), config.all("base-config").map { it.getAttribute("cleartextTrafficPermitted") })
        assertEquals(listOf("true"), config.all("domain-config").map { it.getAttribute("cleartextTrafficPermitted") })
        assertEquals(listOf("localhost", "127.0.0.1"), config.all("domain").map { it.textContent.trim() })
    }

    @Test
    fun theSignInActivityIsPrivateAndHasItsOwnProcess() {
        val activity = xml("main/AndroidManifest.xml").all("activity")
            .singleOrNull { it.getAttributeNS(android, "name") == ".AuthActivity" }

        assertEquals(
            listOf("false", ":auth", emptyList<Element>()),
            listOf(
                activity?.getAttributeNS(android, "exported"),
                activity?.getAttributeNS(android, "process"),
                activity.all("intent-filter"),
            ),
        )
    }

    @Test
    fun theApplicationHasAnIcon() {
        val application = xml("main/AndroidManifest.xml").all("application").single()

        assertEquals("@mipmap/ic_launcher", application.getAttributeNS(android, "icon"))
    }

    @Test
    fun capacitorServesTheAppFromItsOwnOriginOnly() {
        val config = JSONObject(File("../../capacitor.config.json").readText())
        val server = config.getJSONObject("server")
        val platform = config.getJSONObject("android")

        assertEquals("https" to "localhost", server.optString("androidScheme") to server.optString("hostname"))
        assertEquals(false to false, server.has("url") to server.has("allowNavigation"))
        assertEquals(false, platform.opt("useLegacyBridge"))
        // A service worker would answer requests behind the back of the shell's client and its CSP.
        assertEquals(false, platform.opt("resolveServiceWorkerRequests"))
    }

    @Test
    fun theShellDeclaresItsPermissionsAndTheActivityNotificationsOpen() {
        val manifest = File("src/main/AndroidManifest.xml").takeIf { it.isFile }?.let {
            DocumentBuilderFactory.newInstance().apply { isNamespaceAware = true }
                .newDocumentBuilder().parse(it).documentElement
        }
        val permissions = manifest.all("uses-permission").map {
            it.getAttributeNS(android, "name") + it.getAttributeNS(android, "maxSdkVersion")
        }.sorted()

        assertEquals(
            listOf(
                "android.permission.ACCESS_MEDIA_LOCATION",
                "android.permission.ACCESS_NETWORK_STATE",
                "android.permission.FOREGROUND_SERVICE",
                "android.permission.FOREGROUND_SERVICE_DATA_SYNC",
                "android.permission.HIDE_OVERLAY_WINDOWS",
                "android.permission.MANAGE_EXTERNAL_STORAGE",
                "android.permission.POST_NOTIFICATIONS",
                "android.permission.READ_EXTERNAL_STORAGE32",
                "android.permission.READ_MEDIA_IMAGES",
                "android.permission.READ_MEDIA_VIDEO",
                "android.permission.READ_MEDIA_VISUAL_USER_SELECTED",
                "android.permission.REQUEST_IGNORE_BATTERY_OPTIMIZATIONS",
                "android.permission.REQUEST_INSTALL_PACKAGES",
                "android.permission.RUN_USER_INITIATED_JOBS",
                "android.permission.WAKE_LOCK",
            ),
            permissions,
        )
        assertEquals(
            1,
            xml("main/AndroidManifest.xml").all("activity").count {
                "app.devicecloud.android" + it.getAttributeNS(android, "name") == ShellRoute.SHELL_ACTIVITY
            },
        )
    }

    /** The components that carry a run (§7.3): private, and the services of data transfer declared as such. */
    @Test
    fun theLibraryDeclaresTheComponentsOfARun() {
        val manifest = DocumentBuilderFactory.newInstance().apply { isNamespaceAware = true }
            .newDocumentBuilder().parse(File("src/main/AndroidManifest.xml")).documentElement
        fun components(tag: String) = manifest.all(tag).map { component ->
            component.getAttributeNS(android, "name") to
                listOf("exported", "foregroundServiceType", "permission").map { component.getAttributeNS(android, it) }
        }.toMap()

        assertEquals(
            mapOf(
                "app.devicecloud.backup.bridge.CopyNowService" to listOf("false", "dataSync", ""),
                "app.devicecloud.backup.bridge.CopyNowJobService" to
                    listOf("false", "", "android.permission.BIND_JOB_SERVICE"),
                "androidx.work.impl.foreground.SystemForegroundService" to listOf("", "dataSync", ""),
            ),
            components("service"),
        )
        assertEquals(
            mapOf(
                "app.devicecloud.backup.bridge.StopRunReceiver" to listOf("false", "", ""),
                "app.devicecloud.backup.platform.InstallStatusReceiver" to listOf("false", "", ""),
            ),
            components("receiver"),
        )
    }

    private fun packagedCapacitorConfig() = JSONObject(File("../app/src/main/assets/capacitor.config.json").readText())

    @Test
    fun capacitorHttpAndCookiesAreDisabledInThePackagedConfiguration() {
        val plugins = packagedCapacitorConfig().getJSONObject("plugins")

        assertEquals(
            listOf(true, true),
            listOf("CapacitorHttp", "CapacitorCookies").map { plugins.getJSONObject(it).optBoolean("disabled") },
        )
    }

    /** Capacitor registers its own plugins in code: a new one in an upgrade has to be looked at here. */
    @Test
    fun everyCorePluginLeftIsReplacedByALockedOne() {
        val bridge = File("../../node_modules/@capacitor/android/capacitor/src/main/java/com/getcapacitor/Bridge.java")
        val core = Regex("registerPlugin\\(com\\.getcapacitor\\.plugin\\.(\\w+)\\.class\\)")
            .findAll(bridge.readText()).map { it.groupValues[1] }.toSet()
        val plugins = packagedCapacitorConfig().getJSONObject("plugins")
        val left = core.filterNot { plugins.optJSONObject(it)?.optBoolean("disabled") == true }.toSet()

        assertEquals(setOf("CapacitorCookies", "CapacitorHttp", "SystemBars", "WebView"), core)
        assertEquals(setOf("SystemBars", "WebView"), left)
        assertEquals(
            left,
            listOf(LockedSystemBarsPlugin::class.java, LockedWebViewPlugin::class.java)
                .mapNotNull { it.getAnnotation(CapacitorPlugin::class.java)?.name }
                .toSet(),
        )
    }

    @Test
    fun comingBackFromAnotherAppKeepsTheSignInOpen() {
        val manifest = xml("main/AndroidManifest.xml")
        val application = manifest.all("application").single()
        val shell = manifest.all("activity").single { it.getAttributeNS(android, "name") == ".MainActivity" }

        assertEquals("singleTop", shell.getAttributeNS(android, "launchMode"))
        assertEquals(true, application.hasAttributeNS(android, "taskAffinity"))
        assertEquals("", application.getAttributeNS(android, "taskAffinity"))
    }

    @Test
    fun onlyDebugBuildsTrustTheTestAuthority() {
        val debug = xml("debug/res/xml/network_security_config.xml")
        val release = xml("main/res/xml/network_security_config.xml")
        val testAuthority = debug.all("debug-overrides").flatMap { it.all("certificates") }.map { it.getAttribute("src") }

        assertEquals(listOf("@raw/devicecloud_test_ca"), testAuthority)
        assertEquals(emptyList<Element>(), release.all("debug-overrides"))
        // Generated by the build into debug only: neither the certificate nor a key is in the sources.
        val committed = File("../app/src").walk()
            .filter { it.name.startsWith("devicecloud_test") || it.extension in setOf("p12", "jks", "pem", "key") }
        assertEquals(emptyList<File>(), committed.filterNot { "build" in it.path.split('/') }.toList())
        assertEquals(true, File("../app/build.gradle.kts").readText().contains("withBuildType(\"debug\")"))
    }

    @Test
    fun releaseKeepsCapacitorAsConfiguredAndItsWebViewClosedToDebuggers() {
        val config = packagedCapacitorConfig()
        val plugins = config.getJSONObject("plugins")

        assertEquals(setOf("CapacitorCookies", "CapacitorHttp"), plugins.keys().asSequence().toSet())
        assertEquals(
            listOf("{\"disabled\":true}", "{\"disabled\":true}"),
            listOf("CapacitorCookies", "CapacitorHttp").map { plugins.getJSONObject(it).toString() },
        )
        // Without the setting Capacitor enables remote debugging only in debuggable builds.
        assertEquals(false, config.getJSONObject("android").has("webContentsDebuggingEnabled"))
        val sources = listOf("src/main", "../app/src/main/java").flatMap { File(it).walk().filter(File::isFile).toList() }
        assertEquals(emptyList<File>(), sources.filter { "setWebContentsDebuggingEnabled" in it.readText() })
    }
}
