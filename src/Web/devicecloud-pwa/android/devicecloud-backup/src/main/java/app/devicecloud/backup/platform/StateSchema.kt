package app.devicecloud.backup.platform

import android.database.sqlite.SQLiteDatabase

internal typealias Migration = (SQLiteDatabase) -> Unit

/**
 * Migration `i` takes `user_version` from `i` to `i + 1`. Rows are removed by the store and not by
 * foreign keys: the port lets a child row be written before its parent. Instants are fixed-width
 * UTC text, so that they sort as they happen.
 */
internal val STATE_MIGRATIONS: List<Migration> = listOf({ db ->
    listOf(
        // Identity of this base and count of its writing transactions, mirrored in `state.db.mark`.
        "StoreMeta(Id INTEGER PRIMARY KEY CHECK (Id = 1), DbId TEXT NOT NULL, Commits INTEGER NOT NULL)",
        "AgentConfig(Key TEXT PRIMARY KEY, Value TEXT NOT NULL)",
        "JobCopy(JobId TEXT PRIMARY KEY, Revision INTEGER NOT NULL, Enabled INTEGER NOT NULL, " +
            "Json TEXT NOT NULL, ReceivedAt TEXT NOT NULL)",
        "SourceState(JobId TEXT NOT NULL, SourceName TEXT NOT NULL, SourcePosition INTEGER NOT NULL, " +
            "ClientPath TEXT NOT NULL, Kind TEXT NOT NULL, DeviceRootNodeId TEXT NOT NULL, RootIdentity TEXT, " +
            "Baseline TEXT NOT NULL, AccessState TEXT NOT NULL, LastScanAt TEXT, LastScanComplete INTEGER NOT NULL, " +
            "LastFullVerifyAt TEXT, FullVerifyRequired INTEGER NOT NULL, LastProbe TEXT, " +
            "IndexGeneration INTEGER NOT NULL, PRIMARY KEY (JobId, SourceName))",
        "IndexEntry(JobId TEXT NOT NULL, SourceName TEXT NOT NULL, RelativePath TEXT NOT NULL, " +
            "Size INTEGER NOT NULL, MtimeUtc TEXT NOT NULL, Sha256 TEXT, State TEXT NOT NULL, LastResult TEXT, " +
            "LastSeenScanId TEXT NOT NULL, ConfirmedAt TEXT, ChangeSeenAtUtc TEXT, " +
            "PRIMARY KEY (JobId, SourceName, RelativePath)) WITHOUT ROWID",
        "LocalRun(Id TEXT PRIMARY KEY, JobId TEXT NOT NULL, JobRevision INTEGER NOT NULL, ServerRunId TEXT, " +
            "\"Trigger\" TEXT NOT NULL, Kind TEXT NOT NULL, Phase TEXT NOT NULL, ScanId TEXT NOT NULL, " +
            "StartedAt TEXT NOT NULL, FinishedAt TEXT, EndReason TEXT, StatsJson TEXT)",
        "LocalRunBatch(LocalRunId TEXT NOT NULL, Seq INTEGER NOT NULL, BatchId TEXT NOT NULL, " +
            "EntryCount INTEGER NOT NULL, DeletionCount INTEGER NOT NULL, State TEXT NOT NULL, " +
            "PRIMARY KEY (LocalRunId, Seq))",
        "LocalRunEntry(LocalRunId TEXT NOT NULL, Seq INTEGER NOT NULL, SourceName TEXT NOT NULL, " +
            "RelativePath TEXT NOT NULL, Kind TEXT NOT NULL, Size INTEGER, MtimeUtc TEXT, Sha256 TEXT, " +
            "EntryId TEXT, Result TEXT, UploadId TEXT, TusLocation TEXT, Attempts INTEGER NOT NULL, " +
            "PRIMARY KEY (LocalRunId, Seq))",
        "LocalRunIssue(LocalRunId TEXT NOT NULL, Seq INTEGER NOT NULL, SourceName TEXT NOT NULL, " +
            "RelativePath TEXT, Code TEXT NOT NULL, PRIMARY KEY (LocalRunId, Seq))",
        "LocalPendingPlan(JobId TEXT NOT NULL, Seq INTEGER NOT NULL, SourceName TEXT NOT NULL, " +
            "RelativePath TEXT NOT NULL, Kind TEXT NOT NULL, Size INTEGER, MtimeUtc TEXT, Sha256 TEXT, " +
            "PRIMARY KEY (JobId, Seq))",
        "RunLease(Id INTEGER PRIMARY KEY CHECK (Id = 1), OwnerId TEXT NOT NULL, OwnerBootId TEXT NOT NULL, " +
            "Kind TEXT NOT NULL, AcquiredAt TEXT NOT NULL, HeartbeatAt TEXT NOT NULL, " +
            "HeartbeatElapsedNanos INTEGER NOT NULL)",
        "PendingUserRun(JobId TEXT PRIMARY KEY, RequestedAt TEXT NOT NULL)",
        "AlertState(Kind TEXT NOT NULL, Key TEXT NOT NULL, LastShownAt TEXT NOT NULL, PRIMARY KEY (Kind, Key))",
        "UpdateState(Key TEXT PRIMARY KEY, Value TEXT NOT NULL)",
        "StatusNote(Key TEXT PRIMARY KEY, Severity TEXT NOT NULL, Json TEXT NOT NULL, At TEXT NOT NULL)",
    ).forEach { db.execSQL("CREATE TABLE $it") }
}, { db ->
    // What a plan needs to fill the local index: the time of the source and when a change was seen.
    listOf("LocalRunEntry", "LocalPendingPlan").forEach { table ->
        db.execSQL("ALTER TABLE $table ADD COLUMN SourceMtimeUtc TEXT")
        db.execSQL("ALTER TABLE $table ADD COLUMN ChangeSeenAtUtc TEXT")
    }
}, { db ->
    db.execSQL("ALTER TABLE SourceState ADD COLUMN IndexIdentity TEXT")
}, { db ->
    // The runs of a Job are read and pruned by their start.
    db.execSQL("CREATE INDEX LocalRunByJob ON LocalRun(JobId, StartedAt)")
})
