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

/// <summary><c>State</c> is the snake_case name of the Run state.</summary>
public sealed record LastRunSummary(Guid RunId, string State, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt);

/// <summary>A Job as the adapters see it (no domain types): with the path of its DeviceRoot, whether creating it reused that DeviceRoot, and its last Run.</summary>
public sealed record JobView(Guid Id, Guid DeviceId, string Name, Guid TargetFolderId, Guid DeviceRootNodeId, string DeviceRootPath, bool DeviceRootReused,
    IReadOnlyList<SourceInput> Sources, ScheduleInput Schedule, FiltersInput Filters, string DeleteMode, bool Enabled, DateTimeOffset? RunRequestedAt, int Revision,
    LastRunSummary? LastRun, DateTimeOffset? OverdueSince = null, bool ClientPathsHidden = false, DateTimeOffset? LastSuccessfulRunAt = null)
{
    public static JobView Of(BackupJob j, string deviceRootPath, bool reused, LastRunSummary? lastRun)
    {
        static FiltersInput? Map(JobFilters? f) => f is null ? null : new FiltersInput(f.Include, f.Exclude, f.MaxFileSizeBytes, f.ExcludeHidden);
        var s = j.Schedule;
        return new JobView(j.Id.Value, j.DeviceId.Value, j.Name, j.TargetFolderNodeId.Value, j.DeviceRootNodeId.Value, deviceRootPath, reused,
            j.Sources.Select(x => new SourceInput(x.Name, x.ClientPath, Map(x.Filters))).ToList(),
            new ScheduleInput(Snake(s.Kind), s.IntervalMinutes, s.CronExpression, s.TimeZoneId, s.WifiOnly, s.ChargingOnly),
            Map(j.Filters)!, Snake(j.DeleteMode), j.Enabled, j.RunRequestedAt, (int)j.Revision, lastRun, j.OverdueSince, LastSuccessfulRunAt: j.LastSuccessfulRunAt);
    }

    public static string Snake<T>(T value) where T : struct, Enum =>
        System.Text.RegularExpressions.Regex.Replace(value.ToString(), "(?<=[a-z])(?=[A-Z])", "_").ToLowerInvariant();
}

/// <summary>Result of a use case: a value or a stable error code (backup.md 5.2, 7.1).</summary>
public sealed record JobOutcome<T>(T? Value, string? Code)
{
    public bool IsOk => Code is null;

    /// <summary>Which Source failed and why, only with <c>invalid_client_path</c>.</summary>
    public ClientPathIssue? ClientPath { get; init; }
}

/// <summary>Detail of <c>invalid_client_path</c> (issue 0148): the name of the Source, the platform of the Device and the reason. Never the path.</summary>
public sealed record ClientPathIssue(string Source, string Platform, string Reason);

public static class JobOutcome
{
    public static JobOutcome<T> Ok<T>(T value) => new(value, null);

    public static JobOutcome<T> Fail<T>(string code) => new(default, code);
}
