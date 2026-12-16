using DeviceCloud.Backup.Domain;

namespace DeviceCloud.Backup.Application.Jobs;

/// <summary>Filters as the caller sends them (backup.md 7.1); the domain validates them.</summary>
public sealed record FiltersInput(IReadOnlyList<string>? Include = null, IReadOnlyList<string>? Exclude = null, long? MaxFileSizeBytes = null, bool ExcludeHidden = false);

public sealed record SourceInput(string Name, string ClientPath, FiltersInput? Filters = null);

/// <summary><c>Kind</c> is <c>interval</c> or <c>cron</c>.</summary>
public sealed record ScheduleInput(string Kind, int? IntervalMinutes, string? Cron, string TimeZone, bool WifiOnly = false, bool ChargingOnly = false);

/// <summary>The editable part of a Job. <c>DeleteMode</c> is <c>keep</c> or <c>propagate</c>; <c>Enabled</c> null keeps the current value (true when creating).</summary>
public sealed record JobDefinition(string Name, Guid TargetFolderId, IReadOnlyList<SourceInput> Sources, ScheduleInput Schedule, FiltersInput? Filters,
    string DeleteMode, bool? Enabled = null);

public sealed record CreateJobCommand(Guid DeviceId, JobDefinition Definition);

public sealed record LastRunSummary(Guid RunId, RunState State, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt);

/// <summary>A Job with what the PWA shows next to it: the path of its DeviceRoot, whether creating it reused that DeviceRoot, and its last Run.</summary>
public sealed record JobView(BackupJob Job, string DeviceRootPath, bool DeviceRootReused, LastRunSummary? LastRun);

/// <summary>Result of a use case: a value or a stable error code (backup.md 5.2, 7.1).</summary>
public sealed record JobOutcome<T>(T? Value, string? Code)
{
    public bool IsOk => Code is null;
}

public static class JobOutcome
{
    public static JobOutcome<T> Ok<T>(T value) => new(value, null);

    public static JobOutcome<T> Fail<T>(string code) => new(default, code);
}
