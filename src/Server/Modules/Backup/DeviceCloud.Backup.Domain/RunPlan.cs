namespace DeviceCloud.Backup.Domain;

public readonly record struct BatchId(Guid Value)
{
    public static BatchId New() => new(Guid.CreateVersion7());
    public override string ToString() => Value.ToString();
}

public readonly record struct EntryId(Guid Value)
{
    public static EntryId New() => new(Guid.CreateVersion7());
    public override string ToString() => Value.ToString();
}

/// <summary>The opaque identifier of a tus upload (protocolo-backup.md section 5).</summary>
public readonly record struct UploadId(string Value)
{
    public override string ToString() => Value;
}

/// <summary><c>NormalizedName(source) + "/" + normalized segments</c> (backup.md section 2.1).</summary>
public readonly record struct NormalizedKey(string Value)
{
    public override string ToString() => Value;
}

public enum EntryKind { File, Deletion }

public enum EntryClassification { Unchanged, Link, Upload }

/// <summary>State of an entry of a plan. The names are not fixed in backup.md section 2.1: they come from the flows of sections 6.4 to 6.9 (local proposal).</summary>
public enum EntryState { Planned, Unchanged, Linked, Uploading, Uploaded, HashMismatch, Skipped, Failed, NotUploaded, PendingConfirmation, Deleted, DeletionNotFound }

public enum IssueSeverity { Error, Warning }

public enum PendingDeletionState { Pending, Confirmed, Rejected, Expired, Superseded }

public enum MaintenanceStatus { Running, Succeeded, Failed }

public enum BackupMaintenanceKind { AbandonRuns, ReconcileDevices, ReconcileReservations, DetectOverdue, PurgeRunEntries, ExpirePendingDeletions }

/// <summary>A manifest batch received by a Run (the response is kept so a resend answers the same).</summary>
public sealed class BackupRunBatch
{
    public BackupRunId RunId { get; set; }
    public BatchId BatchId { get; set; }
    public string RequestHash { get; set; } = "";
    public int EntryCount { get; set; }
    public int DeletionCount { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public string Response { get; set; } = "{}";
}

public sealed class BackupRunEntry
{
    public BackupRunId RunId { get; set; }
    public EntryId EntryId { get; set; }
    public long Seq { get; set; }
    public BatchId BatchId { get; set; }
    public EntryKind Kind { get; set; }
    public string SourceName { get; set; } = "";
    public string RelativePath { get; set; } = "";
    public NormalizedKey NormalizedKey { get; set; }
    public long? Size { get; set; }
    public DateTimeOffset? SourceMTime { get; set; }
    public string? Sha256 { get; set; }
    public EntryClassification? Classification { get; set; }
    public EntryState State { get; set; }
    public string? ErrorCode { get; set; }
    public UploadId? UploadId { get; set; }
    public long ReservedShareBytes { get; set; }
    public int Attempts { get; set; }
    public NodeId? NodeId { get; set; }
    public Guid? VersionId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class RunIssue
{
    public BackupRunId RunId { get; set; }
    public int Seq { get; set; }
    public string SourceName { get; set; } = "";
    public string RelativePath { get; set; } = "";
    public string Code { get; set; } = "";
    public IssueSeverity Severity { get; set; }
    public string? Detail { get; set; }
    public DateTimeOffset At { get; set; }
}

public sealed class PendingDeletion
{
    public PendingDeletionId Id { get; set; }
    public BackupJobId JobId { get; set; }
    public BackupRunId RunId { get; set; }
    public DeviceId DeviceId { get; set; }
    public UserId UserId { get; set; }
    public PendingDeletionState State { get; set; }
    public int FileCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public UserId? DecidedByUserId { get; set; }
}

public sealed class PendingDeletionItem
{
    public PendingDeletionId PendingDeletionId { get; set; }
    public int Seq { get; set; }
    public NodeId NodeId { get; set; }
    public string SourceName { get; set; } = "";
    public string RelativePath { get; set; } = "";
    public string? Outcome { get; set; }
}

public sealed class DeviceBackupState
{
    public DeviceId DeviceId { get; set; }
    public UserId UserId { get; set; }
    /// <summary>Null when the Device has only been rejected by the protocol version filter and never served.</summary>
    public DateTimeOffset? LastContactAt { get; set; }
    public int? LastProtocolVersion { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string? AgentProduct { get; set; }
    public string? AgentVersion { get; set; }
    public string? AgentOs { get; set; }
    public string? AgentArch { get; set; }
    public DateTimeOffset? AgentReportedAt { get; set; }
    public DateTimeOffset? LastProtocolRejectedAt { get; set; }
    public int? LastRejectedProtocolVersion { get; set; }
}

public sealed class BackupMaintenanceRun
{
    public Guid Id { get; set; }
    public BackupMaintenanceKind Kind { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public MaintenanceStatus Status { get; set; }
    public string Stats { get; set; } = "{}";
}
