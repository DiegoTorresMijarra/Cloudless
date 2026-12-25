package app.devicecloud.android

import android.os.SystemClock
import android.webkit.WebView
import androidx.test.core.app.ActivityScenario
import androidx.test.platform.app.InstrumentationRegistry
import java.util.concurrent.CompletableFuture
import java.util.concurrent.TimeUnit
import org.json.JSONTokener

/** Drives the WebView of the real [MainActivity]. */
class Shell(private val scenario: ActivityScenario<MainActivity>) {
    fun <T> onWebView(block: (WebView) -> T): T {
        val result = CompletableFuture<T>()
        scenario.onActivity { result.complete(block(it.bridge.webView)) }
        return result.get(TIMEOUT_SECONDS, TimeUnit.SECONDS)
    }

    fun evaluate(expression: String): Any? {
        val result = CompletableFuture<String>()
        onWebView { it.evaluateJavascript(expression, result::complete) }
        return JSONTokener(result.get(TIMEOUT_SECONDS, TimeUnit.SECONDS)).nextValue()
    }

    /** Waits for the value of a promise. */
    fun await(promise: String): String {
        evaluate("window.__result = null; ($promise).then(v => window.__result = String(v), e => window.__result = 'error:' + e.code); 0")
        waitUntil { evaluate("window.__result") is String }
        return evaluate("window.__result") as String
    }

    fun waitForApp() = waitUntil {
        evaluate("location.origin === 'https://localhost' && document.readyState === 'complete' && !!window.Capacitor") == true
    }

    fun waitUntil(condition: () -> Boolean) {
        val deadline = SystemClock.uptimeMillis() + TIMEOUT_SECONDS * 1000
        while (!condition()) {
            check(SystemClock.uptimeMillis() < deadline) { "The condition was never met" }
            InstrumentationRegistry.getInstrumentation().waitForIdleSync()
        }
    }

    private companion object {
        const val TIMEOUT_SECONDS = 30L
    }
}
