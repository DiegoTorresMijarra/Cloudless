package app.devicecloud.backup.platform

import androidx.test.core.app.ApplicationProvider
import app.devicecloud.engine.platform.fakes.InMemoryCredentialStore
import java.time.Instant
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertFalse
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

/** Calls that block a shared IO thread (a slow server) must not keep the stores waiting. */
@RunWith(RobolectricTestRunner::class)
class StoreThreadsTest {
    @get:Rule
    val folder = TemporaryFolder()

    private fun answersWithEveryIoThreadBlocked(call: suspend () -> Unit) {
        val release = CountDownLatch(1)
        val blocked = CoroutineScope(Dispatchers.IO)
        repeat(256) { blocked.launch { release.await() } }
        try {
            val caller = thread { runBlocking { call() } }
            caller.join(TimeUnit.SECONDS.toMillis(10))
            assertFalse("the store waits for a shared IO thread", caller.isAlive)
        } finally {
            release.countDown()
        }
    }

    @Test
    fun theStateStoreDoesNotWaitForTheSharedIoThreads() {
        val store = SqliteEngineStateStore(folder.newFolder("engine"), InMemoryCredentialStore()) { Instant.EPOCH }
        try {
            answersWithEveryIoThreadBlocked { store.transaction { config("deviceId") } }
        } finally {
            store.close()
        }
    }

    @Test
    fun theCredentialStoreDoesNotWaitForTheSharedIoThreads() {
        val directory = KeystoreCredentialStore.directoryOf(ApplicationProvider.getApplicationContext())
        val store = KeystoreCredentialStore(directory, JvmCredentialKeys(), {})

        answersWithEveryIoThreadBlocked { store.load() }
    }
}
