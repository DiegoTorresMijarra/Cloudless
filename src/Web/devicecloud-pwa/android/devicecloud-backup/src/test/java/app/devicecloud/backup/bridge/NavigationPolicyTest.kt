package app.devicecloud.backup.bridge

import app.devicecloud.backup.bridge.NavigationDecision.BLOCK
import app.devicecloud.backup.bridge.NavigationDecision.LOAD
import app.devicecloud.backup.bridge.NavigationDecision.OPEN_EXTERNALLY
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

@RunWith(RobolectricTestRunner::class)
class NavigationPolicyTest {
    private fun assertMainFrame(expected: NavigationDecision, vararg urls: String) = assertEquals(
        urls.associateWith { expected },
        urls.associateWith { NavigationPolicy.decide(it, isMainFrame = true) },
    )

    @Test
    fun loadsOnlyTheExactAppOrigin() = assertMainFrame(
        LOAD,
        "https://localhost",
        "https://localhost/",
        "https://localhost/files/a%20b?x=1#y",
    )

    @Test
    fun sendsOtherHttpsToTheSystemBrowser() = assertMainFrame(
        OPEN_EXTERNALLY,
        "https://nas.local:8443/api/downloads/t?ticket=abc",
        "https://localhost:444/",
        "https://localhost:443/",
        "https://localhost.evil.com/",
        "https://localhost./",
        "https://user@localhost/",
        "https://localhost@evil.com/",
        "https://LOCALHOST/",
        "HTTPS://localhost/",
        "https://localhost\\@evil.com/",
        "https://evil.example/",
    )

    @Test
    fun blocksEveryOtherScheme() = assertMainFrame(
        BLOCK,
        "http://localhost/",
        "http://evil.example/",
        "blob:https://localhost/1234",
        "data:text/html,<script>1</script>",
        "javascript:alert(1)",
        "file:///sdcard/x.html",
        "content://media/1",
        "intent://x#Intent;scheme=https;end",
        "market://details?id=x",
        "tel:123",
        "about:srcdoc",
        "https:",
        "https://",
        "https:///path",
        "",
    )

    @Test
    fun blocksCapacitorsInternalRoutes() = assertMainFrame(
        BLOCK,
        "https://localhost/_capacitor_file_/data/data/app.devicecloud.android/x",
        "https://localhost/_capacitor_content_/media/1",
        "https://localhost/_capacitor_http_interceptor_?u=https%3A%2F%2Fevil.example",
        "https://localhost/_capacitor_https_interceptor_/x",
        "https://localhost/%5Fcapacitor_file_/x",
    )

    @Test
    fun recognisesInternalRoutesForSubresources() = assertEquals(
        listOf(true, true, true, false, false),
        listOf(
            "https://localhost/_capacitor_file_/a",
            "https://localhost/_capacitor_content_/a",
            "https://localhost/_capacitor_http_interceptor_",
            "https://localhost/main.js",
            "https://localhost/files?q=_capacitor_file_",
        ).map(NavigationPolicy::isInternalProxy),
    )

    @Test
    fun subframesNeverLeaveTheApp() = assertEquals(
        listOf(LOAD, BLOCK, BLOCK),
        listOf("https://localhost/x", "https://evil.example/", "data:text/html,x")
            .map { NavigationPolicy.decide(it, isMainFrame = false) },
    )

    @Test
    fun logsNeitherPathNorQueryNorPayload() = assertEquals(
        listOf("https://nas.local:8443", "https://evil.example", "data:", "intent:", "invalid URL"),
        listOf(
            "https://nas.local:8443/api/downloads/t?ticket=SECRET",
            "https://user:SECRET@evil.example/SECRET",
            "data:text/plain,SECRET",
            "intent://SECRET#Intent;end",
            "SECRET",
        ).map(NavigationPolicy::describe),
    )
}
