namespace DeviceCloud.Mcp.Tools;

/// <summary>Answers of the backup query tools (mcp.md 4.1). Every name, path and code that a user or an agent wrote is marked.</summary>
public sealed record BackupStatusResult(IReadOnlyList<BackupDeviceItem> Devices);

public sealed record BackupDeviceItem(
    Guid DeviceId, [property: UntrustedText] string Name, string Platform, string Status, DateTimeOffset? LastContactAt, IReadOnlyList<BackupJobItem> Jobs);

public sealed record BackupJobItem(
    Guid JobId, [property: UntrustedText] string Name, bool Enabled, BackupScheduleItem Schedule, IReadOnlyList<BackupSourceItem> Sources, Guid TargetNodeId,
    BackupLastRunItem? LastRun, DateTimeOffset? OverdueSince, int DeletionPending);

public sealed record BackupLastRunItem(Guid RunId, string Status, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, BackupStatsItem Stats);

public sealed record BackupScheduleItem(string Kind, int? IntervalMinutes, string? Cron, string TimeZone, bool WifiOnly, bool ChargingOnly);

public sealed record BackupSourceItem([property: UntrustedText] string Name);

public sealed record BackupRunsResult(IReadOnlyList<BackupRunItem> Items, string? NextCursor);

public sealed record BackupRunItem(
    Guid Id, string State, string? PlanPhase, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string? EndReason, BackupStatsItem Stats);

public sealed record BackupRunResult(BackupRunDetail Run, BackupStatsItem Stats, IReadOnlyList<BackupIssueItem> Issues, bool Truncated);

public sealed record BackupRunDetail(
    Guid Id, Guid JobId, string State, string? PlanPhase, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string? EndReason);

public sealed record BackupStatsItem(
    int Seen, int Unchanged, int Linked, int Uploaded, long UploadedBytes, long LinkedBytes, int Deleted, int DeletionPending, int DeletionNotFound,
    IReadOnlyDictionary<string, int> ErrorsByCode, IReadOnlyDictionary<string, int> WarningsByCode, int SkippedChanging, int NotUploaded, int LateCommits);

public sealed record BackupIssueItem(
    [property: UntrustedText] string Source, [property: UntrustedText] string Path, [property: UntrustedText] string Code, string Severity);
