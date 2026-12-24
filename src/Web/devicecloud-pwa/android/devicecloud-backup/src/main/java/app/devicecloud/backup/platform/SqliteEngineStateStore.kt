package app.devicecloud.backup.platform

import android.content.Context
import android.database.sqlite.SQLiteDatabase
import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.StateTransaction
import java.io.File
import java.time.Instant

internal typealias Migration = (SQLiteDatabase) -> Unit

internal val STATE_MIGRATIONS: List<Migration> = listOf({})

class SqliteEngineStateStore internal constructor(
    private val directory: File,
    private val credentials: CredentialStore,
    private val migrations: List<Migration> = STATE_MIGRATIONS,
    private val now: () -> Instant = Instant::now,
) : EngineStateStore, AutoCloseable {
    constructor(context: Context, credentials: CredentialStore) : this(directoryOf(context), credentials)

    override suspend fun <T> transaction(block: StateTransaction.() -> T): T = error("skeleton")

    internal suspend fun <T> inspect(block: (SQLiteDatabase) -> T): T = error("skeleton")

    override fun close() = Unit

    internal companion object {
        const val FILE_NAME = "state.db"

        fun directoryOf(context: Context) = File(context.noBackupFilesDir, "engine")
    }
}
