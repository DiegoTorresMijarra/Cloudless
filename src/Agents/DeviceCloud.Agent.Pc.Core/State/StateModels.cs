using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.State;

// Rows of the local state (agente-pc.md 3.2). Relative paths are the ones of the protocol: with '/', exact, not normalized.

public static class AgentConfigKeys
{
    public const string ServerUrls = "serverUrls";
    public const string DeviceId = "deviceId";
    public const string DeviceName = "deviceName";
    public const string Platform = "platform";
    public const string LinkedAt = "linkedAt";
    public const string CredentialState = "credentialState";
    public const string UploadBandwidthLimitBytesPerSecond = "uploadBandwidthLimitBytesPerSecond";
    public const string JobsETag = "jobsETag";
    public const string IndexGeneration = "indexGeneration";
}

/// <summary>How the state was found when it was opened.</summary>
public enum StateOpening
{
    Existing,
    Created,

    /// <summary>The previous database was corrupt or could not be migrated; it was set aside and a new one created.</summary>
    Rebuilt,
}

public sealed record JobCopy(Guid JobId, int Revision, bool Enabled, string Json, DateTimeOffset ReceivedAt);

public enum BaselineState { None, Established }

public enum SourceProbeState { Ok, NotFound, Unsupported, Changed, SuspiciousEmpty, Error }

public sealed record SourceState(
    Guid JobId,
    int SourcePosition,
    string SourceName,
    string ClientPath,
    Guid DeviceRootNodeId,
    RootIdentity? RootIdentity,
    BaselineState Baseline,
    DateTimeOffset? LastScanAt,
    bool LastScanComplete,
    DateTimeOffset? LastFullVerifyAt,
    bool FullVerifyRequired,
    SourceProbeState LastProbe,
    int IndexGeneration);

public enum IndexEntryState { Pending, Confirmed, DeletionReported }

public sealed record IndexEntry(
    Guid JobId,
    string SourceName,
    string RelativePath,
    long Size,
    DateTimeOffset MTimeUtc,
    string Sha256,
    FileId? FileIdentity,
    IndexEntryState State,
    string? LastResult,
    Guid LastSeenScanId,
    DateTimeOffset? ConfirmedAt);

public enum LocalRunKind { Normal, FullVerify, Continuation }

public enum LocalRunPhase { Scanning, Planning, Closing, Uploading, Completing, Done, Failed, Cancelled }

public sealed record LocalRun(
    Guid Id,
    Guid JobId,
    int JobRevision,
    Guid? ServerRunId,
    RunTrigger Trigger,
    LocalRunKind Kind,
    LocalRunPhase Phase,
    Guid ScanId,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    string? EndReason,
    string? StatsJson);

public enum PlanEntryKind { File, Deletion }

public sealed record PendingPlanEntry(
    Guid JobId,
    int Seq,
    string SourceName,
    string RelativePath,
    PlanEntryKind Kind,
    long? Size,
    DateTimeOffset? MTimeUtc,
    string? Sha256);

public enum LocalRunBatchState { Pending, Accepted }

public sealed record LocalRunBatch(Guid LocalRunId, int Seq, Guid BatchId, int EntryCount, int DeletionCount, LocalRunBatchState State);

public sealed record LocalRunEntry(
    Guid LocalRunId,
    int Seq,
    string SourceName,
    string RelativePath,
    PlanEntryKind Kind,
    long? Size,
    DateTimeOffset? MTimeUtc,
    string? Sha256,
    Guid? EntryId,
    string? Result,
    string? UploadId,
    string? TusLocation,
    int Attempts);

public sealed record LocalRunIssue(Guid LocalRunId, int Seq, string SourceName, string? RelativePath, string Code);

public enum LocalCommandKind { Link, Unlink, RunNow, Restore, Stop, Refresh }

public enum LocalCommandState { Queued, Running, Succeeded, Failed, Cancelled }

public sealed record LocalCommand(
    Guid Id,
    LocalCommandKind Kind,
    string ArgsJson,
    LocalCommandState State,
    string? ProgressJson,
    string? ResultJson,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int RequestedByPid);

public enum RestoreItemState { Pending, Done, Skipped, Failed }

public sealed record RestoreItem(
    Guid CommandId,
    int Seq,
    string ServerPath,
    Guid NodeId,
    Guid VersionId,
    string Sha256,
    long Size,
    DateTimeOffset SourceMTime,
    string LocalPath,
    RestoreItemState State,
    string? Reason);

public enum StatusSeverity { Info, Warning, Error }

public sealed record StatusNote(string Key, StatusSeverity Severity, string Json, DateTimeOffset At);
