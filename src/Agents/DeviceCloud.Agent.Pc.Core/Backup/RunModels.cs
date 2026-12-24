using DeviceCloud.Agent.Pc.Core.Scheduling;

namespace DeviceCloud.Agent.Pc.Core.Backup;

public sealed record RunOptions
{
    /// <summary>How often each source is reconciled with its full plan (agente-pc.md 4.12).</summary>
    public TimeSpan FullVerifyInterval { get; init; } = TimeSpan.FromDays(7);

    /// <summary>A last reconciliation further ahead of the clock than this counts as due.</summary>
    public TimeSpan ClockSkewTolerance { get; init; } = new SchedulerOptions().ClockSkewWarning;

    /// <summary>How often the conditions of the job and the bandwidth limit are read again while uploading.</summary>
    public TimeSpan ConditionRecheckInterval { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>The largest piece of a file sent in one request.</summary>
    public long UploadChunkMaxBytes { get; init; } = 32L << 20;
}

public enum PlanningStatus
{
    /// <summary>The plan is closed; what is left of the run is uploading and completing it.</summary>
    ReadyToUpload,

    /// <summary>The server failed the run for lack of quota; not retried until the next schedule.</summary>
    QuotaExceeded,

    /// <summary>The server does not open a run for this job now.</summary>
    Rejected,

    /// <summary>The run was ended before its plan was closed.</summary>
    RunEnded,
}

public sealed record PlanningResult(PlanningStatus Status, Guid? LocalRunId = null, string? Code = null, TimeSpan? RetryAfter = null);

/// <summary>The server has the Job in a newer revision than the one the agent is working with: nothing is planned or uploaded until the Jobs are read again.</summary>
public sealed class JobOutdatedException(Guid jobId) : Exception($"The Job {jobId} changed on the server.");
