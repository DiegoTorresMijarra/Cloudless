namespace DeviceCloud.Agent.Pc.State.Sqlite;

/// <summary>Numbered migrations of state.db: the script at index n takes the schema to version n + 1. Never edited once released.</summary>
internal static class Schema
{
    public const string VersionTable =
        "CREATE TABLE IF NOT EXISTS SchemaVersion(Version INTEGER PRIMARY KEY, AppliedAt TEXT NOT NULL)";

    public static readonly IReadOnlyList<string> Migrations =
    [
        """
        CREATE TABLE AgentConfig(Key TEXT PRIMARY KEY, Value TEXT NOT NULL);

        CREATE TABLE JobCopy(JobId TEXT PRIMARY KEY, Revision INTEGER NOT NULL, Enabled INTEGER NOT NULL,
            Json TEXT NOT NULL, ReceivedAt TEXT NOT NULL);

        CREATE TABLE SourceState(JobId TEXT NOT NULL, SourcePosition INTEGER NOT NULL, SourceName TEXT NOT NULL,
            ClientPath TEXT NOT NULL, DeviceRootNodeId TEXT NOT NULL, RootVolumeId TEXT, RootFileId TEXT,
            Baseline TEXT NOT NULL, LastScanAt TEXT, LastScanComplete INTEGER NOT NULL, LastFullVerifyAt TEXT,
            FullVerifyRequired INTEGER NOT NULL, LastProbe TEXT NOT NULL, IndexGeneration INTEGER NOT NULL,
            PRIMARY KEY (JobId, SourceName));

        CREATE TABLE IndexEntry(JobId TEXT NOT NULL, SourceName TEXT NOT NULL, RelativePath TEXT NOT NULL,
            Size INTEGER NOT NULL, MTimeUtc TEXT NOT NULL, Sha256 TEXT NOT NULL, FileIdentity TEXT,
            State TEXT NOT NULL, LastResult TEXT, LastSeenScanId TEXT NOT NULL, ConfirmedAt TEXT,
            PRIMARY KEY (JobId, SourceName, RelativePath));

        CREATE TABLE LocalRun(Id TEXT PRIMARY KEY, JobId TEXT NOT NULL, JobRevision INTEGER NOT NULL, ServerRunId TEXT,
            Trigger TEXT NOT NULL, Kind TEXT NOT NULL, Phase TEXT NOT NULL, ScanId TEXT NOT NULL,
            StartedAt TEXT NOT NULL, FinishedAt TEXT, EndReason TEXT, Stats TEXT);

        CREATE TABLE LocalPendingPlan(JobId TEXT NOT NULL, Seq INTEGER NOT NULL, SourceName TEXT NOT NULL,
            RelativePath TEXT NOT NULL, Kind TEXT NOT NULL, Size INTEGER, MTimeUtc TEXT, Sha256 TEXT,
            PRIMARY KEY (JobId, Seq));

        CREATE TABLE LocalRunBatch(LocalRunId TEXT NOT NULL REFERENCES LocalRun(Id) ON DELETE CASCADE,
            Seq INTEGER NOT NULL, BatchId TEXT NOT NULL, EntryCount INTEGER NOT NULL, DeletionCount INTEGER NOT NULL,
            State TEXT NOT NULL, PRIMARY KEY (LocalRunId, Seq));

        CREATE TABLE LocalRunEntry(LocalRunId TEXT NOT NULL REFERENCES LocalRun(Id) ON DELETE CASCADE,
            Seq INTEGER NOT NULL, SourceName TEXT NOT NULL, RelativePath TEXT NOT NULL, Kind TEXT NOT NULL,
            Size INTEGER, MTimeUtc TEXT, Sha256 TEXT, EntryId TEXT, Result TEXT, UploadId TEXT, TusLocation TEXT,
            Attempts INTEGER NOT NULL, PRIMARY KEY (LocalRunId, Seq));

        CREATE TABLE LocalRunIssue(LocalRunId TEXT NOT NULL REFERENCES LocalRun(Id) ON DELETE CASCADE,
            Seq INTEGER NOT NULL, SourceName TEXT NOT NULL, RelativePath TEXT, Code TEXT NOT NULL,
            PRIMARY KEY (LocalRunId, Seq));

        CREATE TABLE LocalCommand(Id TEXT PRIMARY KEY, Kind TEXT NOT NULL, Args TEXT NOT NULL, State TEXT NOT NULL,
            Progress TEXT, Result TEXT, CreatedAt TEXT NOT NULL, UpdatedAt TEXT NOT NULL,
            RequestedByPid INTEGER NOT NULL);

        CREATE TABLE RestoreItem(CommandId TEXT NOT NULL REFERENCES LocalCommand(Id) ON DELETE CASCADE,
            Seq INTEGER NOT NULL, ServerPath TEXT NOT NULL, NodeId TEXT NOT NULL, VersionId TEXT NOT NULL,
            Sha256 TEXT NOT NULL, Size INTEGER NOT NULL, SourceMTime TEXT NOT NULL, LocalPath TEXT NOT NULL,
            State TEXT NOT NULL, Reason TEXT, PRIMARY KEY (CommandId, Seq));

        CREATE TABLE StatusNote(Key TEXT PRIMARY KEY, Severity TEXT NOT NULL, Json TEXT NOT NULL, At TEXT NOT NULL);
        """,
    ];
}
