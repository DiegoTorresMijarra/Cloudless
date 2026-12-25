package app.devicecloud.backup.bridge

import android.content.Intent
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

private const val ID = "0192f0c1-2222-7333-8444-555566667777"

@RunWith(RobolectricTestRunner::class)
class ShellNavigationTest {
    private fun intent(route: String?, jobId: String? = null, runId: String? = null) = Intent()
        .putExtra("route", route)
        .putExtra("jobId", jobId)
        .putExtra("runId", runId)

    @Test
    fun passesAKnownRouteWithItsIdentifiers() {
        val event = navigateEvent(intent("job-runs", ID, ID))

        assertEquals("job-runs", event?.opt("route"))
        assertEquals("$ID $ID", event?.getJSONObject("params")?.let { "${it.opt("jobId")} ${it.opt("runId")}" })
    }

    @Test
    fun knowsEveryRouteOfTheShell() {
        val routes = listOf("device-status", "job-runs", "pending-deletions", "relink", "update")

        assertEquals(routes, routes.map { navigateEvent(intent(it))?.opt("route") })
    }

    @Test
    fun dropsAnythingElse() {
        listOf(
            intent(null),
            intent("https://evil.example"),
            intent("../admin"),
            intent("job-runs", "../../x"),
            intent("job-runs", ID, "javascript:alert(1)"),
        ).forEach { assertNull(navigateEvent(it)) }
        assertNull(navigateEvent(null))
    }

    @Test
    fun dropsAnIntentReplayedFromTheRecentApps() {
        assertNull(navigateEvent(intent("relink").addFlags(Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY)))
    }

    @Test
    fun answersEachIntentOnce() {
        val intent = intent("relink")

        assertEquals("relink", navigateEvent(intent)?.opt("route"))
        assertNull(navigateEvent(intent))
    }

    @Test
    fun thePluginEmitsItAndKeepsItForThePage() {
        val plugin = DeviceCloudBackupPlugin()
        plugin.onNavigationIntent(intent("update"))
        val listener = RecordingCall(com.getcapacitor.JSObject().put("eventName", "navigate")).also(plugin::addListener)

        assertEquals("update", listener.resolved?.opt("route"))
    }
}
