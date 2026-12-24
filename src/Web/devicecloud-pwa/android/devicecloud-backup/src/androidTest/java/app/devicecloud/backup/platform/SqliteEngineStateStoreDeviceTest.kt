package app.devicecloud.backup.platform

import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import app.devicecloud.engine.platform.contract.EngineStateStoreContract
import app.devicecloud.engine.platform.contract.EngineStateStoreHarness
import app.devicecloud.engine.platform.fakes.InMemoryCredentialStore
import java.io.File
import java.io.RandomAccessFile
import java.time.Instant
import kotlinx.coroutines.runBlocking
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith

/** The same contract and the recovery from damage, on the SQLite of a real Android. */
@RunWith(AndroidJUnit4::class)
class SqliteEngineStateStoreDeviceTest : EngineStateStoreContract() {
    private val directory =
        File(ApplicationProvider.getApplicationContext<android.content.Context>().noBackupFilesDir, "engine-test")
    private val stores = mutableListOf<SqliteEngineStateStore>()

    private fun open(): SqliteEngineStateStore {
        stores.forEach { it.close() }
        return SqliteEngineStateStore(directory, InMemoryCredentialStore()).also { stores += it }
    }

    override fun newHarness(): EngineStateStoreHarness = object : EngineStateStoreHarness() {
        override fun newStore() = open()
    }

    @Before
    fun clean() {
        directory.deleteRecursively()
    }

    @After
    fun closeStores() {
        stores.forEach { it.close() }
        directory.deleteRecursively()
    }

    @Test
    fun aTruncatedBaseIsSetAside() = runBlocking {
        val store = open()
        store.transaction { repeat(2000) { putConfig("key$it", "v".repeat(100)) } }
        store.close()
        val database = File(directory, "state.db")
        RandomAccessFile(database, "rw").use { it.setLength(it.length() / 2) }

        val rebuilt = open().transaction { config("key1") }

        assertNull(rebuilt)
        assertEquals(1, directory.list()!!.count { it.startsWith("state.db.corrupt-") && !it.endsWith("-wal") })
    }

    @Test
    fun aBaseWithoutItsWalIsSetAside() = runBlocking {
        val writer = open()
        writer.transaction { putConfig("old", "1") }
        writer.inspect { it.rawQuery("PRAGMA wal_checkpoint(TRUNCATE)", null).use { c -> c.moveToFirst() } }
        writer.transaction { putConfig("new", "2") }
        val copy = File(directory, "copy").apply { mkdirs() }
        listOf("state.db", "state.db.mark").forEach { File(directory, it).copyTo(File(copy, it)) }
        val reopened = SqliteEngineStateStore(copy, InMemoryCredentialStore(), STATE_MIGRATIONS) { Instant.EPOCH }
        stores += reopened

        assertNull(reopened.transaction { config("old") })
    }
}
