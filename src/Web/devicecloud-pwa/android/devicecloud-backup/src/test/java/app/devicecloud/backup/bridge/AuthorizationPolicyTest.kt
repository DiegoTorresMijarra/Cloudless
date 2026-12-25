package app.devicecloud.backup.bridge

import app.devicecloud.backup.bridge.AuthorizationDecision.BLOCK
import app.devicecloud.backup.bridge.AuthorizationDecision.CAPTURE
import app.devicecloud.backup.bridge.AuthorizationDecision.LOAD
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

@RunWith(RobolectricTestRunner::class)
class AuthorizationPolicyTest {
    private val servers = listOf("https://nas.local:8443", "https://nas.example.com")
    private val redirect = "https://app.devicecloud.invalid/oauth/callback"
    private val query = "response_type=code&client_id=devicecloud-android" +
        "&redirect_uri=https%3A%2F%2Fapp.devicecloud.invalid%2Foauth%2Fcallback&state=s&code_challenge=c"

    private fun accepted(url: String, loopback: Boolean = false) =
        AuthorizationPolicy.authorizationUrl(url, servers + "http://127.0.0.1:5000", loopback)

    @Test
    fun acceptsTheAuthorizationEndpointOfAConfiguredServer() = assertEquals(
        listOf(
            "https://nas.local:8443/connect/authorize?$query",
            "https://nas.example.com/connect/authorize?$query",
        ),
        listOf(
            accepted("https://NAS.local:8443/connect/authorize?$query"),
            accepted("https://nas.example.com:443/connect/authorize?$query"),
        ),
    )

    @Test
    fun acceptsLoopbackHttpOnlyInDebugBuilds() {
        val url = "http://127.0.0.1:5000/connect/authorize?$query"

        assertEquals(url to null, accepted(url, loopback = true) to accepted(url))
    }

    @Test
    fun rejectsAnyOtherUrl() {
        val rejected = listOf(
            "https://evil.example/connect/authorize?$query",
            "https://nas.local/connect/authorize?$query",
            "https://nas.local:8443.evil.example/connect/authorize?$query",
            "https://user@nas.local:8443/connect/authorize?$query",
            "https://evil.example@nas.local:8443/connect/authorize?$query",
            "https://evil.example\\@nas.local:8443/connect/authorize?$query",
            "http://nas.local:8443/connect/authorize?$query",
            "https://nas.local:8443/connect/authorize/?$query",
            "https://nas.local:8443/connect/authorize/../logout?$query",
            "https://nas.local:8443/connect/token?$query",
            "https://nas.local:8443/connect/authorize",
            "https://nas.local:8443/connect/authorize?$query#x",
            "https://nas.local:8443/connect/authorize?${query.replace("devicecloud-android", "devicecloud-pwa")}",
            "https://nas.local:8443/connect/authorize?$query&client_id=other",
            "https://nas.local:8443/connect/authorize?${query.replace("%2Fcallback", "%2Fcallback%2Fx")}",
            "https://nas.local:8443/connect/authorize?$query&redirect_uri=https%3A%2F%2Fevil.example",
            "javascript:alert(1)",
            "",
        )

        assertEquals(emptyList<String>(), rejected.filter { accepted(it) != null })
        // The table is meaningless if the base URL it varies is rejected too.
        assertEquals("https://nas.local:8443/connect/authorize?$query", accepted("https://nas.local:8443/connect/authorize?$query"))
    }

    private fun decide(url: String, isMainFrame: Boolean = true) =
        AuthorizationPolicy.decide(url, isMainFrame, servers, false)

    @Test
    fun decidesEveryNavigationOfTheSignIn() {
        val table = mapOf(
            "$redirect?code=a&state=s" to CAPTURE,
            redirect to CAPTURE,
            "https://nas.local:8443/login?returnUrl=%2Fconnect%2Fauthorize" to LOAD,
            "https://nas.example.com/connect/authorize?x=1" to LOAD,
            "$redirect/x?code=a&state=s" to BLOCK,
            "$redirect/?code=a" to BLOCK,
            "https://app.devicecloud.invalid:444/oauth/callback?code=a" to BLOCK,
            "http://app.devicecloud.invalid/oauth/callback?code=a" to BLOCK,
            "https://app.devicecloud.invalid.evil.example/oauth/callback?code=a" to BLOCK,
            "https://app.devicecloud.invalid/other" to BLOCK,
            "https://evil.example/" to BLOCK,
            "https://nas.local/" to BLOCK,
            "http://nas.local:8443/" to BLOCK,
            "https://user@nas.local:8443/" to BLOCK,
            "data:text/html,x" to BLOCK,
            "intent://x#Intent;end" to BLOCK,
            "market://details?id=x" to BLOCK,
            "file:///sdcard/x.html" to BLOCK,
        )

        assertEquals(table, table.mapValues { decide(it.key) })
    }

    @Test
    fun aFrameCannotEndTheSignIn() = assertEquals(BLOCK, decide("$redirect?code=a&state=s", isMainFrame = false))

    @Test
    fun rebuildsTheCallbackWithTheParametersOfOAuthOnly() = assertEquals(
        listOf(
            "$redirect?code=a%2Bb&state=s%20t&iss=https%3A%2F%2Fnas.local%3A8443%2F",
            "$redirect?error=access_denied&state=s",
        ),
        listOf(
            AuthorizationPolicy.callbackUrl("$redirect?state=s%20t&code=a%2Bb&iss=https%3A%2F%2Fnas.local%3A8443%2F&x=1#f"),
            AuthorizationPolicy.callbackUrl("$redirect?error=access_denied&error_description=d&state=s"),
        ),
    )

    @Test
    fun anIncompleteOrAmbiguousRedirectGivesNoCallback() {
        val urls = listOf(
            "$redirect?code=a", "$redirect?state=s", "$redirect?code=a&code=b&state=s",
            "$redirect?code=a&state=s&state=t", "$redirect?code=a&error=e&state=s", "$redirect/x?code=a&state=s",
        )

        assertEquals(emptyList<String>(), urls.filter { AuthorizationPolicy.callbackUrl(it) != null })
        assertEquals("$redirect?code=a&state=s", AuthorizationPolicy.callbackUrl("$redirect?code=a&state=s"))
    }
}
