package app.devicecloud.backup.platform

import android.content.Context
import android.database.sqlite.SQLiteAccessPermException
import android.database.sqlite.SQLiteCantOpenDatabaseException
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteDatabaseCorruptException
import android.database.sqlite.SQLiteDatabaseLockedException
import android.database.sqlite.SQLiteDiskIOException
import android.database.sqlite.SQLiteFullException
import android.database.sqlite.SQLiteOutOfMemoryException
import android.database.sqlite.SQLiteReadOnlyDatabaseException
import android.database.sqlite.SQLiteTableLockedException
import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.CredentialUnreadable
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.NewerStateSchema
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.platform.StoredCredential
import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import java.nio.file.Files
import java.time.Instant
import java.time.ZoneOffset
import java.time.format.DateTimeFormatter
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import org.json.JSONArray

private const val GENERATION = "indexGeneration"

private val COPY_DATE = DateTimeFormatter.ofPattern("uuuuMMdd'T'HHmmss'Z'").withZone(ZoneOffset.UTC)

private val SIDE_FILES = listOf("-wal", "-shm", "-journal")

/** What `state.db.mark` remembers of the base, outside of it. */
private data class Mark(val dbId: String, val commits: Long, val generation: Long)

private fun writeAndSync(file: File, bytes: ByteArray) = FileOutputStream(file).use {
    it.write(bytes)
    it.fd.sync()
}

/**
 * The state on the framework SQLite (app-android.md §5). A base that cannot be trusted (corrupt,
 * not migratable, or behind or other than the one of the mark) is set aside as
 * `state.db.corrupt-<date>` and rebuilt empty: without index there are no baselines, so nothing
 * is ever deleted because of it (ADR-0010).
 */
class SqliteEngineStateStore internal constructor(
    private val directory: File,
    private val credentials: CredentialStore,
    private val migrations: List<Migration> = STATE_MIGRATIONS,
    private val writeDurably: (File, ByteArray) -> Unit = ::writeAndSync,
    private val now: () -> Instant = Instant::now,
) : EngineStateStore, AutoCloseable {
    constructor(context: Context, credentials: CredentialStore) : this(directoryOf(context), credentials)

    private val mutex = Mutex()

    /** Its own threads: calls that wait for a server must not keep the state from being read. */
    @OptIn(ExperimentalCoroutinesApi::class)
    private val threads = Dispatchers.IO.limitedParallelism(1)
    private val main = File(directory, FILE_NAME)
    private val markFile = File(directory, "$FILE_NAME.mark")
    private val markTemp = File(directory, "$FILE_NAME.mark-${UUID.randomUUID()}")

    @Volatile
    private var database: SQLiteDatabase? = null
    private var corrupt = false

    override suspend fun <T> transaction(block: StateTransaction.() -> T): T = locked { db ->
        // Immediate: the lock of the writer is taken before reading (§7.6).
        db.beginTransactionNonExclusive()
        var mark: Mark? = null
        val result = try {
            val transaction = SqliteStateTransaction(db)
            val value = transaction.block()
            if (transaction.wrote) {
                db.execSQL("UPDATE StoreMeta SET Commits = Commits + 1")
                mark = currentMark(db)
            }
            db.setTransactionSuccessful()
            value
        } finally {
            db.endTransaction()
        }
        // Already committed: a mark left behind is still accepted, so failing to write it is not an error.
        mark?.let {
            try {
                writeMark(it)
            } catch (_: IOException) {
            }
        }
        result
    }

    /** Direct access for the tests of this module. */
    internal suspend fun <T> inspect(block: (SQLiteDatabase) -> T): T = locked(block)

    override fun close() {
        database?.close()
        database = null
    }

    private suspend fun <T> locked(block: (SQLiteDatabase) -> T): T = mutex.withLock {
        withContext(threads) {
            val db = database ?: openingAlone().also { database = it }
            try {
                block(db)
            } catch (e: SQLiteDatabaseCorruptException) {
                corrupt = true
                close()
                throw e
            }
        }
    }

    /** One instance of the process at a time: opening deletes and renames files of the folder. */
    private suspend fun openingAlone(): SQLiteDatabase =
        opening.computeIfAbsent(directory.absolutePath) { Mutex() }.withLock { open() }

    private suspend fun open(): SQLiteDatabase {
        // Another thread may create it meanwhile, which is not a failure.
        Files.createDirectories(directory.toPath())
        if (corrupt || isNotADatabase()) {
            setAside(null)
            corrupt = false
        }
        // Left without their base, they would be replayed over the new one.
        if (!main.exists()) SIDE_FILES.forEach { delete(File(main.path + it)) }
        // Of processes that died while writing the mark. That of a live instance may go too: its rename fails,
        // which is ignored, and a mark that lags behind the base is accepted.
        directory.listFiles().orEmpty().filter { it.name.startsWith("$FILE_NAME.mark-") }.forEach { it.delete() }
        val db = try {
            openFile()
        } catch (e: SQLiteDatabaseCorruptException) {
            setAside(null)
            return open()
        }
        var usable = false
        try {
            val version = db.version
            if (version > migrations.size) throw NewerStateSchema(version, migrations.size)
            if (version > 0 && !isTrusted(db)) {
                setAside(db)
                return open()
            }
            // Read before writing anything: if it fails, the next attempt builds the base again.
            val credential = if (version == 0) loadCredential() else null
            try {
                migrate(db, version, credential)
            } catch (e: NewerStateSchema) {
                throw e
            } catch (e: Exception) {
                // A failure on a new base, or one that may pass, says nothing about the data.
                if (version == 0 || isTransient(e)) throw e
                setAside(db)
                return open()
            }
            usable = true
            return db
        } catch (e: SQLiteDatabaseCorruptException) {
            setAside(db)
            return open()
        } finally {
            if (!usable) db.close()
        }
    }

    private fun openFile(): SQLiteDatabase = SQLiteDatabase.openDatabase(
        main,
        SQLiteDatabase.OpenParams.Builder()
            .addOpenFlags(
                SQLiteDatabase.CREATE_IF_NECESSARY or SQLiteDatabase.ENABLE_WRITE_AHEAD_LOGGING or
                    SQLiteDatabase.NO_LOCALIZED_COLLATORS,
            )
            .setSynchronousMode("FULL")
            // The default handler deletes the file.
            .setErrorHandler { }
            .build(),
    ).apply {
        setForeignKeyConstraintsEnabled(true)
        // Inside a transaction so that it reaches the connection that writes.
        beginTransactionNonExclusive()
        try {
            rawQuery("PRAGMA secure_delete = ON", null).use { it.moveToFirst() }
            setTransactionSuccessful()
        } finally {
            endTransaction()
        }
    }

    private fun isNotADatabase(): Boolean {
        if (main.length() == 0L) return false
        val header = ByteArray(16)
        val read = main.inputStream().use { it.read(header) }
        return read < header.size || !header.contentEquals("SQLite format 3\u0000".toByteArray())
    }

    private fun isTrusted(db: SQLiteDatabase): Boolean {
        val sound = db.rawQuery("PRAGMA quick_check", null).use { it.moveToFirst() && it.getString(0) == "ok" }
        if (!sound) return false
        val mark = readMark() ?: return true
        val current = currentMark(db) ?: return false
        // Ahead of the mark is a process that died right after committing; behind it, lost data.
        return current.dbId == mark.dbId && current.commits >= mark.commits
    }

    private suspend fun loadCredential(): StoredCredential? = try {
        credentials.load()
    } catch (e: CredentialUnreadable) {
        null
    }

    private fun migrate(db: SQLiteDatabase, from: Int, credential: StoredCredential?) {
        if (from == migrations.size) return
        var created: Mark? = null
        db.beginTransaction()
        try {
            // Read again inside: another connection may have migrated the base meanwhile.
            val current = db.version
            if (current > migrations.size) throw NewerStateSchema(current, migrations.size)
            migrations.drop(current).forEach { it(db) }
            if (current == 0) {
                db.execSQL(
                    "INSERT INTO StoreMeta(Id, DbId, Commits) VALUES (1, ?, 0)",
                    arrayOf<Any>(UUID.randomUUID().toString()),
                )
                configure(SqliteStateTransaction(db), credential)
                created = currentMark(db)
            }
            db.version = migrations.size
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
        created?.let {
            // The mark of the base before this one would get the new one set aside.
            markFile.delete()
            try {
                writeMark(it)
            } catch (_: IOException) {
            }
        }
    }

    /** `AgentConfig` of a new base. Whether the link was confirmed cannot be told from the credential. */
    private fun configure(state: StateTransaction, credential: StoredCredential?) {
        state.putConfig(GENERATION, ((readMark()?.generation ?: 0) + 1).toString())
        if (credential == null) return
        state.putConfig("deviceId", credential.deviceId)
        state.putConfig("serverUrls", JSONArray(credential.serverUrls).toString())
        state.putConfig("platform", "android")
    }

    private fun currentMark(db: SQLiteDatabase): Mark? {
        val generation = db.rawQuery("SELECT Value FROM AgentConfig WHERE Key = '$GENERATION'", null).use {
            if (it.moveToFirst()) it.getString(0).toLongOrNull() else null
        }
        return db.rawQuery("SELECT DbId, Commits FROM StoreMeta", null).use {
            // The generation never goes back, even if the configuration is emptied.
            if (!it.moveToFirst()) null else Mark(it.getString(0), it.getLong(1), maxOf(generation ?: 0, readMark()?.generation ?: 0))
        }
    }

    private fun readMark(): Mark? {
        if (!markFile.isFile) return null
        // Damaged, it says nothing about the base.
        val parts = markFile.readText().split(' ')
        return Mark(
            parts[0],
            parts.getOrNull(1)?.toLongOrNull() ?: return null,
            parts.getOrNull(2)?.toLongOrNull() ?: return null,
        )
    }

    private fun writeMark(mark: Mark) {
        writeDurably(markTemp, "${mark.dbId} ${mark.commits} ${mark.generation}".toByteArray())
        if (!markTemp.renameTo(markFile)) throw IOException("Cannot write the mark of the state")
    }

    /**
     * Keeps the base and its side files as the only copy. It renames them while [db] is still open,
     * because closing first would fold the log into the base or remove it.
     */
    private fun setAside(db: SQLiteDatabase?) {
        directory.listFiles().orEmpty().filter { it.name.startsWith("$FILE_NAME.corrupt-") }.forEach(::delete)
        val copy = "$FILE_NAME.corrupt-${COPY_DATE.format(now())}"
        // The base goes last: cut halfway, the next opening still finds it and finishes.
        (SIDE_FILES + "").forEach { suffix ->
            val file = File(main.path + suffix)
            if (file.exists() && !file.renameTo(File(directory, copy + suffix))) {
                throw IOException("Cannot set the state aside")
            }
        }
        db?.close()
    }

    private fun delete(file: File) {
        if (file.exists() && !file.delete()) throw IOException("Cannot delete ${file.name}")
    }

    private fun isTransient(e: Exception) = e is SQLiteFullException || e is SQLiteDatabaseLockedException ||
        e is SQLiteTableLockedException || e is SQLiteDiskIOException || e is SQLiteCantOpenDatabaseException ||
        e is SQLiteReadOnlyDatabaseException || e is SQLiteOutOfMemoryException || e is SQLiteAccessPermException

    internal companion object {
        const val FILE_NAME = "state.db"

        private val opening = ConcurrentHashMap<String, Mutex>()

        fun directoryOf(context: Context) = File(context.noBackupFilesDir, "engine")
    }
}
