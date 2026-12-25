package app.devicecloud.backup.bridge

import android.app.Application
import androidx.test.core.app.ApplicationProvider
import app.devicecloud.engine.platform.fakes.InMemoryCredentialStore
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.io.IOException

/** What is launched and forgotten must not close the app when the state cannot be written. */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [33])
class AgentScopesTest {
    private val context: Application = ApplicationProvider.getApplicationContext()
    private val uncaught = mutableListOf<Throwable>()
    private var previous: Thread.UncaughtExceptionHandler? = null

    @Before
    fun start() {
        AgentGraph.replaceForTest(context, InMemoryCredentialStore())
        previous = Thread.getDefaultUncaughtExceptionHandler()
        Thread.setDefaultUncaughtExceptionHandler { _, e -> synchronized(uncaught) { uncaught += e } }
    }

    @After
    fun stop() {
        Thread.setDefaultUncaughtExceptionHandler(previous)
        AgentGraph.replaceForTest(null, null)
    }

    @Test
    fun aFailureOfTheProcessScopeClosesNothing() = assertNothingUncaught(AgentGraph.of(context).processScope)

    @Test
    fun aFailureOfACopyNowClosesNothing() = assertNothingUncaught(copies)

    private fun assertNothingUncaught(scope: CoroutineScope) {
        runBlocking { scope.launch { throw IOException("database or disk is full") }.join() }
        assertEquals(emptyList<Throwable>(), synchronized(uncaught) { uncaught.toList() })
    }
}
