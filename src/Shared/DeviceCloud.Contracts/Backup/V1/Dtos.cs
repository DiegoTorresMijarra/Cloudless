using System.Text.Json.Serialization;

namespace DeviceCloud.Contracts.Backup.V1;

// Wire DTOs of the Device Cloud backup protocol, version 1 (protocolo-backup.md section 7).
// Serialized with ProtocolJson.Options: camelCase, snake_case enum strings, UTC RFC 3339 dates.

public enum ScheduleKind { Interval, Cron }

public enum DeleteMode { Keep, Propagate }

public enum RunTrigger { Scheduled, Manual }

public enum RunState { Planning, Uploading, Completed, CompletedWithErrors, Cancelled, Abandoned, Failed }

public enum PlanPhase { Open, Closing, Linking }

public enum IssueSeverity { Error, Warning }

public sealed record ProtocolLimits(
    int BatchMaxEntries,
    int BatchMaxBytes,
    int PlanMaxEntries,
    int PathMaxChars,
    int PathMaxSegments,
    long MaxFileBytes,
    long MaxPatchBytes,
    int MaxConcurrentUploads,
    int RequestsPerMinute,
    int TusRequestsPerMinute,
    int RunInactivityMinutes,
    int MaxRunDays,
    int RestoreRequestsPerMinute,
    int MaxConcurrentRestoreDownloads);

public sealed record ProtocolInfo(int Current, int Minimum, IReadOnlyList<int> Supported, ProtocolLimits Limits);

public sealed record ProtocolUnsupportedProblem(string Code, int Minimum, int Current);

public sealed record AgentFilters(
    IReadOnlyList<string> Include,
    IReadOnlyList<string> Exclude,
    long? MaxFileSizeBytes,
    bool ExcludeHidden);

public sealed record AgentSchedule(
    ScheduleKind Kind,
    int? IntervalMinutes,
    string? Cron,
    string TimeZone,
    bool WifiOnly,
    bool ChargingOnly);

public sealed record AgentJobSource(string Name, string ClientPath, AgentFilters? Filters);

public sealed record AgentJob(
    Guid Id,
    string Name,
    int Revision,
    bool Enabled,
    Guid DeviceRootNodeId,
    DeleteMode DeleteMode,
    AgentSchedule Schedule,
    IReadOnlyList<AgentJobSource> Sources,
    AgentFilters? Filters,
    bool RunRequested);

/// <summary>Per Device settings sent with its Jobs (issue 0179); a null limit means no limit.</summary>
public sealed record AgentDeviceSettings(long? UploadBandwidthLimitBytesPerSecond);

public sealed record DeviceJobsResponse(Guid DeviceId, DateTimeOffset ServerTime, IReadOnlyList<AgentJob> Jobs, AgentDeviceSettings? Device = null);

public sealed record OpenRunRequest(Guid JobId, RunTrigger Trigger);

public sealed record RunDto(
    Guid Id,
    Guid JobId,
    RunState State,
    PlanPhase? PlanPhase,
    int JobRevision,
    DateTimeOffset StartedAt,
    int AcceptedBatches,
    int AcceptedEntries,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Resumed = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EndReason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? FinishedAt = null);

// Sha256 and Mtime travel as raw strings so that a bad value is a per-entry error (invalid_hash, invalid_mtime), not a rejected batch.
public sealed record ManifestFileEntry(string Source, string Path, long Size, string Mtime, string Sha256);

public sealed record ManifestDeletionEntry(string Source, string Path);

public sealed record ManifestBatchRequest(
    Guid BatchId,
    IReadOnlyList<ManifestFileEntry> Entries,
    IReadOnlyList<ManifestDeletionEntry> Deletions);

public sealed record FileEntryResult(
    int Index,
    Guid? EntryId,
    string Result,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? UploadId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Code = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Warnings = null);

public sealed record DeletionEntryResult(
    int Index,
    Guid? EntryId,
    string Result,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Code = null);

public sealed record ManifestBatchResponse(
    Guid BatchId,
    IReadOnlyList<FileEntryResult> Entries,
    IReadOnlyList<DeletionEntryResult> Deletions);

public sealed record ClosePlanRequest(int BatchCount, int EntryCount, int DeletionCount);

public sealed record DeletionSummary(int Trashed, int PendingConfirmation, int NotFound);

public sealed record ClosePlanResponse(
    string Phase,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Linked = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Remaining = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? PendingUploads = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ConvertedToUpload = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DeletionSummary? Deletions = null);

public sealed record QuotaShortfall(string Scope, long RequiredBytes, long AvailableBytes, long MissingBytes);

public sealed record PendingUploadDto(Guid EntryId, string Source, string Path, long Size, string Sha256, string UploadId);

/// <summary>A page of <see cref="PendingUploadDto"/>; <c>NextCursor</c> is null on the last page.</summary>
public sealed record PendingUploadsResponse(IReadOnlyList<PendingUploadDto> Items, string? NextCursor);

public sealed record UploadStatusDto(
    string UploadId,
    string State,
    long Offset,
    long Size,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Result = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? VersionId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? NodeId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] UploadErrorDto? Error = null);

public sealed record UploadErrorDto(string Code, bool Retryable);

public sealed record ReplanRequest(Guid EntryId, long Size, string Mtime, string Sha256);

public sealed record ReplanResponse(
    string Result,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? UploadId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Code = null);

public sealed record ClientIssue(string Source, string Path, string Code);

public sealed record CompleteRunRequest(IReadOnlyList<ClientIssue> ClientIssues);

public sealed record RunStats(
    int Seen,
    int Unchanged,
    int Linked,
    int Uploaded,
    long UploadedBytes,
    long LinkedBytes,
    int Deleted,
    int DeletionPending,
    int DeletionNotFound,
    IReadOnlyDictionary<string, int> ErrorsByCode,
    IReadOnlyDictionary<string, int> WarningsByCode,
    int SkippedChanging,
    int NotUploaded,
    int LateCommits);

public sealed record RunIssueDto(string Path, string Code, IssueSeverity Severity);

public sealed record RunReport(
    Guid RunId,
    RunState State,
    RunStats Stats,
    IReadOnlyList<RunIssueDto> Issues);

public sealed record CancelRunRequest(bool Failed, string? Reason);
