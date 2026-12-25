package app.devicecloud.backup.platform

import app.devicecloud.engine.platform.CredentialStore
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteDatabaseCorruptException
import android.database.sqlite.SQLiteDatabaseLockedException
import android.database.sqlite.SQLiteDiskIOException
import android.database.sqlite.SQLiteFullException
import androidx.test.core.app.ApplicationProvider
import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.platform.BaselineState
import app.devicecloud.engine.platform.IndexEntry
import app.devicecloud.engine.platform.IndexState
import app.devicecloud.engine.platform.LeaseKind
import app.devicecloud.engine.platform.LocalRunEntry
import app.devicecloud.engine.platform.NewerStateSchema
import app.devicecloud.engine.platform.PlanItemKind
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.platform.StoredCredential
import app.devicecloud.engine.platform.fakes.FakeEngineClock
import app.devicecloud.engine.platform.fakes.InMemoryCredentialStore
import java.io.File
import java.io.RandomAccessFile
import java.time.Instant
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.withTimeoutOrNull
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

private const val REFRESH_TOKEN = "rt-7f3a9c51-never-on-disk"

@RunWith(RobolectricTestRunner::class)
class SqliteEngineStateStoreTest {
    @get:Rule
    val folder = TemporaryFolder()

    private val credentials = InMemoryCredentialStore()
    private val stores = mutableListOf<SqliteEngineStateStore>()
    private val at = Instant.parse("2026-03-04T05:06:07Z")
    private lateinit var directory: File

    @Before
    fun linkDevice() = runBlocking {
        directory = folder.newFolder("engine")
        credentials.save(StoredCredential(REFRESH_TOKEN, "device-1", listOf("https://a.example", "http://b.lan"), at))
    }

    @After
    fun closeStores() = stores.forEach { it.close() }

    private fun open(
        dir: File = directory,
        migrations: List<Migration> = STATE_MIGRATIONS,
        day: Instant = at,
    ) = SqliteEngineStateStore(dir, credentials, migrations) { day }.also { stores += it }

    private fun <T> SqliteEngineStateStore.tx(block: StateTransaction.() -> T): T = runBlocking { transaction(block) }

    private fun <T> SqliteEngineStateStore.sql(block: (SQLiteDatabase) -> T): T = runBlocking { inspect(block) }

    private fun SqliteEngineStateStore.value(query: String) = sql { db ->
        db.rawQuery(query, null).use {
            assertTrue(it.moveToFirst())
            it.getString(0)
        }
    }

    private val database get() = File(directory, "state.db")

    private fun setAside() = directory.list().orEmpty().filter { ".corrupt-" in it }.sorted()

    private fun entry(path: String) =
        IndexEntry("job", "photos", path, 10, at, "ab".repeat(32), IndexState.Confirmed, null, "scan-1", at, null)

    /** A base with a configured Job, an established source and [count] confirmed files. */
    private fun SqliteEngineStateStore.fill(count: Int = 2000) = tx {
        putConfig("indexGeneration", "4")
        putConfig("deviceName", "Pixel")
        putSourceState(established())
        repeat(count) { putIndexEntry(entry("DCIM/IMG_%06d_%s.jpg".format(it, "x".repeat(80)))) }
    }

    private fun established() = app.devicecloud.engine.platform.SourceState(
        "job", 0, "photos", "Internal/DCIM", app.devicecloud.engine.platform.SourceStateKind.Path, "node-1", null,
        BaselineState.Established, app.devicecloud.engine.platform.AccessState.Ok, at, true, at, false, null, 4,
    )

    /** The base was set aside: nothing that could lead to a deletion is left (ADR-0010). */
    private fun assertRebuilt(store: SqliteEngineStateStore, generation: String? = "5") {
        store.tx {
            assertEquals("device-1", config("deviceId"))
            assertEquals("[\"https://a.example\",\"http://b.lan\"]", config("serverUrls")?.replace("\\/", "/"))
            assertEquals("android", config("platform"))
            if (generation != null) assertEquals(generation, config("indexGeneration"))
            // Whether the link was confirmed cannot be told from the credential.
            assertNull(config("credentialState"))
            assertEquals(emptyList<Any>(), jobs())
            assertEquals(emptyList<Any>(), sourceStates("job"))
            assertEquals(emptyList<Any>(), indexEntries("job", "photos", null, 10))
        }
        assertTrue("no copy of the damaged base", setAside().any { it == "state.db.corrupt-20260304T050607Z" })
    }

    /** Two instances opening at once: the one that loses the creation still has its folder. */
    @Test
    fun folderCreatedByAnotherInstanceMeanwhileIsUsed() {
        val raced = LosingTheCreation(File(folder.root, "raced").path)

        assertEquals(emptyList<Any>(), open(raced).tx { pendingUserRuns() })
    }

    /** Two instances creating the base at once would delete each other's side files. */
    @Test
    fun oneInstanceAtATimeOpensAFolder() = runBlocking {
        val inside = CompletableDeferred<Unit>()
        val release = CompletableDeferred<Unit>()
        val slow = object : CredentialStore by credentials {
            override suspend fun load(): StoredCredential? {
                inside.complete(Unit)
                release.await()
                return credentials.load()
            }
        }
        val dir = File(folder.root, "shared")
        val first = SqliteEngineStateStore(dir, slow).also { stores += it }
        val second = open(dir)
        val one = async { first.transaction { pendingUserRuns() } }
        inside.await()

        val two = async { second.transaction { pendingUserRuns() } }
        // Bounded wait for something that must not happen: it can only pass by mistake, never fail by it.
        val early = withTimeoutOrNull(1_000) { two.await() }
        release.complete(Unit)

        assertNull("the second instance opened while the first one was opening", early)
        assertEquals(emptyList<Any>(), one.await())
        assertEquals(emptyList<Any>(), two.await())
    }

    @Test
    fun theDatabaseLivesInNoBackupAndIsConfiguredAsSpecified() {
        val context = ApplicationProvider.getApplicationContext<android.content.Context>()
        val store = SqliteEngineStateStore(context, credentials).also { stores += it }

        store.tx { putConfig("k", "v") }

        assertTrue(File(context.noBackupFilesDir, "engine/state.db").isFile)
        assertEquals("wal", store.value("PRAGMA journal_mode"))
        assertEquals("2", store.value("PRAGMA synchronous"))
        assertEquals("1", store.value("PRAGMA foreign_keys"))
        assertEquals("1", store.value("PRAGMA secure_delete"))
        assertEquals("4", store.value("PRAGMA user_version"))
        assertEquals("LocalRun", store.value("SELECT tbl_name FROM sqlite_master WHERE name = 'LocalRunByJob'"))
    }

    @Test
    fun theFirstStartTakesTheConfigurationFromTheCredential() {
        open().tx {
            assertEquals("device-1", config("deviceId"))
            assertEquals("1", config("indexGeneration"))
        }
        assertEquals(emptyList<String>(), setAside())
    }

    @Test
    fun aResultChangesTheRunEntryAndTheIndexInOneTransaction() {
        val store = open()
        val pending = LocalRunEntry("run", 1, "photos", "a", PlanItemKind.File, 1, at, null, null, null, null, null, 0)
        store.tx {
            putRunEntry(pending)
            putIndexEntry(entry("a").copy(state = IndexState.Pending))
        }

        assertThrows(IllegalStateException::class.java) {
            store.tx<Unit> {
                putRunEntry(pending.copy(result = "Uploaded"))
                putIndexEntry(entry("a"))
                error("the process dies here")
            }
        }

        store.close()
        open().tx {
            assertEquals(listOf(pending), runEntries("run", null, 10))
            assertEquals(IndexState.Pending, indexEntry("job", "photos", "a")?.state)
        }
    }

    @Test
    fun corruptPagesSetTheBaseAsideAndRebuildItWithoutBaseline() {
        open().apply { fill() }.close()
        RandomAccessFile(database, "rw").use {
            it.seek(it.length() / 2)
            it.write(ByteArray(16 * 4096) { 0x5A })
        }

        assertRebuilt(open())
    }

    @Test
    fun aTruncatedFileIsCorruption() {
        open().apply { fill() }.close()
        RandomAccessFile(database, "rw").use { it.setLength(it.length() / 2) }

        assertRebuilt(open())
    }

    @Test
    fun anEmptiedFileIsNotAFirstStart() {
        open().apply { fill() }.close()
        RandomAccessFile(database, "rw").use { it.setLength(0) }

        val store = open()

        store.tx {
            assertEquals("5", config("indexGeneration"))
            assertEquals(emptyList<Any>(), indexEntries("job", "photos", null, 10))
        }
    }

    @Test
    fun aFileThatIsNotADatabaseIsCorruption() {
        open().apply { fill() }.close()
        database.writeBytes(ByteArray(8192) { 7 })

        assertRebuilt(open())
    }

    @Test
    fun aDeletedBaseIsANewGeneration() {
        open().apply { fill() }.close()
        assertTrue(database.delete())

        open().tx {
            assertEquals("5", config("indexGeneration"))
            assertEquals(emptyList<Any>(), sourceStates("job"))
        }
    }

    @Test
    fun committedDataMissingBecauseTheWalIsGoneIsNotTrusted() {
        val writer = open(folder.newFolder("writer"))
        writer.fill(10)
        writer.sql { it.rawQuery("PRAGMA wal_checkpoint(TRUNCATE)", null).use { c -> c.moveToFirst() } }
        writer.tx { deleteIndexEntry("job", "photos", "nothing"); putIndexEntry(entry("uploaded-after-checkpoint")) }
        val from = folder.root.resolve("writer")
        from.listFiles()!!.filter { !it.name.endsWith("-wal") && !it.name.endsWith("-shm") }
            .forEach { it.copyTo(File(directory, it.name)) }

        assertRebuilt(open())
    }

    @Test
    fun theWalOfAnotherBaseIsNotTrusted() {
        val other = open(folder.newFolder("other"))
        other.fill(300)
        open().apply { fill(10) }.close()
        File(folder.root, "other/state.db-wal").copyTo(File(directory, "state.db-wal"))

        val store = open()

        store.tx {
            assertEquals(emptyList<Any>(), indexEntries("job", "photos", null, 10))
            assertEquals(emptyList<Any>(), sourceStates("job"))
        }
        assertTrue(setAside().any { it.endsWith("-wal") })
    }

    @Test
    fun theSideFilesGoWithTheBaseAndOnlyOneCopyIsKept() {
        open().apply { fill() }.close()
        database.writeBytes(ByteArray(8192) { 7 })
        File(directory, "state.db-wal").writeBytes(ByteArray(64) { 1 })
        File(directory, "state.db-shm").writeBytes(ByteArray(64) { 2 })
        File(directory, "state.db.corrupt-20200101T000000Z").writeText("old")
        File(directory, "state.db.corrupt-20200101T000000Z-wal").writeText("old")

        open(day = at).tx { }

        assertEquals(
            listOf("", "-shm", "-wal").map { "state.db.corrupt-20260304T050607Z$it" }.sorted(),
            setAside(),
        )
        assertEquals(1, File(directory, "state.db.corrupt-20260304T050607Z-wal").readBytes().first().toInt())
    }

    @Test
    fun orphanSideFilesDoNotContaminateANewBase() {
        File(directory, "state.db-wal").writeBytes(ByteArray(4096) { 1 })
        File(directory, "state.db-journal").writeBytes(ByteArray(4096) { 1 })

        open().tx { putConfig("k", "v") }

        assertFalse(File(directory, "state.db-journal").exists())
        assertEquals(emptyList<String>(), setAside())
    }

    @Test
    fun aDamagedMarkDoesNotStopTheEngine() {
        open().apply { fill(10) }.close()
        File(directory, "state.db.mark").writeText("half")

        val store = open()

        assertEquals("Pixel", store.tx { config("deviceName") })
    }

    @Test
    fun aMarkThatCannotBeWrittenDoesNotFailACommittedTransaction() {
        val store = open()
        store.tx { putConfig("kept", "before") }
        val mark = File(directory, "state.db.mark")
        mark.delete()
        mark.mkdir()

        store.tx { putConfig("kept", "value") }

        assertEquals("value", store.tx { config("kept") })
    }

    @Test
    fun aMarkOfANewBaseThatCannotBeWrittenDoesNotSetItAside() {
        open().apply { fill(3) }.close()
        assertTrue(database.delete())
        val full = SqliteEngineStateStore(directory, credentials, STATE_MIGRATIONS, { _, _ -> throw java.io.IOException("disk full") }) { at }
            .also { stores += it }

        val failure = runCatching { full.tx { putConfig("kept", "value") } }.exceptionOrNull()

        assertNull("$failure", failure)
        full.close()
        val store = open()
        assertEquals("value", store.tx { config("kept") })
        assertEquals("5", store.tx { config("indexGeneration") })
        assertEquals(emptyList<String>(), setAside())
    }

    @Test
    fun aBaseCreatedByAnotherConnectionMeanwhileIsNotMigratedAgain() {
        // Another spelling of the folder: a connection that the lock of the process does not cover.
        val other = open(File(directory, "."))
        val racing = object : CredentialStore by credentials {
            override suspend fun load(): StoredCredential? {
                other.transaction { putConfig("kept", "by the other") }
                return credentials.load()
            }
        }
        val store = SqliteEngineStateStore(directory, racing, STATE_MIGRATIONS) { at }.also { stores += it }

        val kept = runCatching { store.tx { config("kept") } }

        assertEquals("by the other", kept.getOrElse { it.toString() })
        assertEquals(emptyList<String>(), setAside())
    }

    @Test
    fun theTemporaryMarksOfDeadProcessesAreRemoved() {
        val left = File(directory, "state.db.mark-0f8b9a52-dead")
        left.writeText("half")

        open().tx { putConfig("k", "v") }

        assertFalse(left.exists())
        assertTrue(File(directory, "state.db.mark").isFile)
    }

    @Test
    fun aMigrationKeepsTheDataOfEachPreviousVersion() {
        val next: Migration = { it.execSQL("CREATE TABLE Extra(Id INTEGER PRIMARY KEY)") }
        open().apply { fill(3) }.close()

        val upgraded = open(migrations = STATE_MIGRATIONS + next)

        upgraded.tx { assertEquals(3, indexEntries("job", "photos", null, 10).size) }
        assertEquals("5", upgraded.value("PRAGMA user_version"))
        assertEquals("0", upgraded.value("SELECT COUNT(*) FROM Extra"))
        assertEquals(emptyList<String>(), setAside())
    }

    @Test
    fun aMigrationThatFailsHalfwaySetsTheBaseAsideWhole() {
        open().apply { fill(3) }.close()
        val failsOnData: Migration = { db ->
            db.execSQL("CREATE TABLE Half(Id INTEGER)")
            db.rawQuery("SELECT COUNT(*) FROM IndexEntry", null).use {
                it.moveToFirst()
                check(it.getInt(0) == 0) { "cannot convert" }
            }
        }

        val store = open(migrations = STATE_MIGRATIONS + failsOnData)

        assertRebuilt(store)
        val old = SQLiteDatabase.openDatabase(
            File(directory, "state.db.corrupt-20260304T050607Z").path, null, SQLiteDatabase.OPEN_READWRITE,
        )
        old.use {
            assertEquals(4, it.version)
            it.rawQuery("SELECT COUNT(*) FROM sqlite_master WHERE name = 'Half'", null).use { c ->
                c.moveToFirst()
                assertEquals(0, c.getInt(0))
            }
        }
    }

    @Test
    fun aFullDiskABusyBaseOrAnIoErrorIsNotCorruption() {
        open().apply { fill(3) }.close()

        listOf(SQLiteFullException("full"), SQLiteDatabaseLockedException("busy"), SQLiteDiskIOException("io"))
            .forEach { failure ->
                val store = open(migrations = STATE_MIGRATIONS + { _: SQLiteDatabase -> throw failure })
                assertThrows(failure.javaClass) { store.tx { } }
                store.close()
            }
        val store = open()
        assertThrows(SQLiteFullException::class.java) { store.tx<Unit> { throw SQLiteFullException("full") } }

        store.tx { assertEquals(3, indexEntries("job", "photos", null, 10).size) }
        assertEquals(emptyList<String>(), setAside())
    }

    @Test
    fun corruptionFoundWhileRunningSetsTheBaseAsideAtTheNextOpening() {
        val store = open()
        store.fill(3)

        assertThrows(SQLiteDatabaseCorruptException::class.java) {
            store.tx<Unit> { throw SQLiteDatabaseCorruptException("page 7") }
        }

        assertRebuilt(store)
    }

    @Test
    fun aNewerSchemaIsLeftUntouchedAndTheEngineDoesNotStart() {
        open().apply { fill(3) }.apply { sql { it.version = 99 } }.close()
        val before = database.readBytes()

        val store = open()
        val failure = assertThrows(NewerStateSchema::class.java) { store.tx { } }
        assertThrows(NewerStateSchema::class.java) { store.tx { } }

        assertEquals(99, failure.found)
        assertEquals(4, failure.supported)
        assertTrue(before.contentEquals(database.readBytes()))
        assertEquals(emptyList<String>(), setAside())
    }

    @Test
    fun aRebuildCutShortByTheCredentialStoreIsCompletedOnTheNextAttempt() {
        open().apply { fill(3) }.close()
        database.writeBytes(ByteArray(8192) { 7 })
        var broken = true
        val flaky = object : app.devicecloud.engine.platform.CredentialStore by credentials {
            override suspend fun load(): StoredCredential? {
                if (broken) throw java.io.IOException("Keystore busy")
                return credentials.load()
            }
        }
        val store = SqliteEngineStateStore(directory, flaky, STATE_MIGRATIONS) { at }.also { stores += it }
        assertThrows(java.io.IOException::class.java) { store.tx { } }

        broken = false

        assertRebuilt(store)
    }

    @Test
    fun anUnreadableCredentialStillGivesAnEmptyBaseOfANewGeneration() {
        open().apply { fill(3) }.close()
        database.writeBytes(ByteArray(8192) { 7 })
        credentials.unreadable = true

        open().tx {
            assertNull(config("deviceId"))
            assertEquals("5", config("indexGeneration"))
        }
    }

    @Test
    fun noSecretReachesTheFiles() {
        val store = open()
        store.fill(20)
        store.tx { putConfig("deviceName", "Pixel 9") }

        val files = directory.listFiles()!!
        val onDisk = files.joinToString("") { it.readBytes().toString(Charsets.ISO_8859_1) }
        assertTrue("the search sees what is stored", "Pixel 9" in onDisk)
        assertFalse(REFRESH_TOKEN in onDisk)
    }

    @Test
    fun aLargeIndexIsPagedByItsKeyWithoutSortingIt() {
        val store = open()
        store.tx { repeat(5000) { putIndexEntry(entry("f%06d".format(it))) } }

        val seen = generateSequence(store.tx { indexEntries("job", "photos", null, 500) }) { page ->
            page.lastOrNull()?.let { last -> store.tx { indexEntries("job", "photos", last.relativePath, 500) } }
        }.takeWhile { it.isNotEmpty() }.sumOf { it.size }

        assertEquals(5000, seen)
        val plan = store.sql { db ->
            db.rawQuery(
                "EXPLAIN QUERY PLAN SELECT * FROM IndexEntry WHERE JobId = 'job' AND SourceName = 'photos' " +
                    "AND RelativePath > 'f' ORDER BY RelativePath LIMIT 500",
                null,
            ).use { c -> buildString { while (c.moveToNext()) appendLine(c.getString(c.columnCount - 1)) } }
        }
        assertTrue(plan, "SEARCH" in plan && "RelativePath>?" in plan && "TEMP B-TREE" !in plan)
    }

    @Test
    fun twoConnectionsCompetingForTheGateGetOneLease() {
        val first = open()
        first.tx { }
        val second = open()
        second.tx { }
        val clock = FakeEngineClock()

        val permits = runBlocking {
            (1..20).map { i ->
                async(Dispatchers.Default) {
                    // Its own mutex: only the transaction of the base can tell the two connections apart.
                    val connection = if (i % 2 == 0) first else second
                    RunGate(connection, clock, "boot", mutex = Mutex()).tryAcquire(LeaseKind.Worker, "job$i")
                }
            }.awaitAll()
        }

        assertEquals(1, permits.count { it != null })
        assertEquals(20, second.tx { pendingUserRuns().size })
        assertNotNull(first.tx { runLease() })
    }

    @Test
    fun aBaseOfTheFirstVersionKeepsItsRowsWhenItIsUpgraded() {
        val first = open(migrations = STATE_MIGRATIONS.take(1))
        first.tx { putConfig("indexGeneration", "4") }
        first.sql { db ->
            db.execSQL(
                "INSERT INTO LocalRunEntry(LocalRunId, Seq, SourceName, RelativePath, Kind, Size, MtimeUtc, Sha256, Attempts) " +
                    "VALUES ('run', 0, 'photos', 'a.jpg', 'File', 10, '$at', 'aa', 2)",
            )
            db.execSQL(
                "INSERT INTO LocalPendingPlan(JobId, Seq, SourceName, RelativePath, Kind, Size, MtimeUtc, Sha256) " +
                    "VALUES ('job', 0, 'photos', 'b.jpg', 'File', 11, '$at', 'bb')",
            )
        }
        first.close()

        open().tx {
            assertEquals("4", config("indexGeneration"))
            val row = runEntries("run", null, 10).single()
            assertEquals(listOf("a.jpg", "aa", 2), listOf(row.relativePath, row.sha256, row.attempts))
            assertNull(row.sourceMtimeUtc)
            assertNull(row.changeSeenAtUtc)
            assertEquals("b.jpg", pendingPlan("job", null, 10).single().relativePath)
        }
        assertEquals(emptyList<String>(), setAside())
    }
}
