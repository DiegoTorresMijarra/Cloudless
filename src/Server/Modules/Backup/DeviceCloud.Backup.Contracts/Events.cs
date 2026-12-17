namespace DeviceCloud.Backup.Contracts;

/// <summary>An event of the Backup module (backup.md section 8.1). Published in process after the commit, with no outbox.</summary>
public interface IBackupEvent;

public interface IBackupEventHandler<in TEvent> where TEvent : IBackupEvent
{
    Task HandleAsync(TEvent @event, CancellationToken ct);
}

public enum BackupRunFinalStatus { Completed, CompletedWithErrors }

public enum BackupRunFailureState { Failed, Cancelled, Abandoned }

public enum BackupEventSeverity { Warning, Error }

public sealed record BackupRunStatsSummary(int Seen, int Unchanged, int Linked, int Uploaded, long UploadedBytes, int Deleted, int Errors);

public sealed record BackupRunCompleted(Guid RunId, Guid JobId, Guid DeviceId, Guid UserId, BackupRunFinalStatus Status, BackupRunStatsSummary Stats) : IBackupEvent;

/// <summary>Severity is <see cref="BackupEventSeverity.Warning"/> for <c>max_duration</c> and for a cancellation by the user or a superadmin; <see cref="BackupEventSeverity.Error"/> otherwise.</summary>
public sealed record BackupRunFailed(Guid RunId, Guid JobId, Guid DeviceId, Guid UserId, BackupRunFailureState State, string EndReason, BackupEventSeverity Severity) : IBackupEvent;

public sealed record BackupJobOverdue(Guid JobId, Guid DeviceId, Guid UserId, DateTimeOffset? LastSuccessfulRunAt, DateTimeOffset OverdueSince) : IBackupEvent;

public sealed record MassDeletionPendingConfirmation(Guid PendingDeletionId, Guid JobId, Guid DeviceId, Guid UserId, int FileCount, DateTimeOffset ExpiresAt) : IBackupEvent;
