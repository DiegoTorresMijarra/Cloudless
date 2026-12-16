using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Jobs;

/// <summary>Issue 0109: creates a Job from an interactive Session (backup.md 6.1).</summary>
public sealed class CreateJob(JobSupport support, IBackupJobRepository jobs, IBackupUnitOfWork unitOfWork, IBackupDeviceLock deviceLock)
{
    private readonly object[] _dependencies = [support, jobs, unitOfWork, deviceLock];

    public Task<JobOutcome<JobView>> ExecuteAsync(CurrentPrincipal principal, CreateJobCommand command, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(JobOutcome.Fail<JobView>("not_implemented"));
}

/// <summary>Issue 0109: edits a Job; <c>expectedRevision</c> comes from <c>If-Match</c> (null: absent).</summary>
public sealed class UpdateJob(JobSupport support, IBackupJobRepository jobs, IBackupUnitOfWork unitOfWork, IBackupDeviceLock deviceLock)
{
    private readonly object[] _dependencies = [support, jobs, unitOfWork, deviceLock];

    public Task<JobOutcome<JobView>> ExecuteAsync(CurrentPrincipal principal, Guid jobId, long? expectedRevision, JobDefinition definition, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(JobOutcome.Fail<JobView>("not_implemented"));
}

/// <summary>Issue 0109: delete, enable, disable and run-now of a Job.</summary>
public sealed class ManageJob(JobSupport support, IBackupJobRepository jobs, IBackupUnitOfWork unitOfWork)
{
    private readonly object[] _dependencies = [support, jobs, unitOfWork];

    public Task<JobOutcome<bool>> DeleteAsync(CurrentPrincipal principal, Guid jobId, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(JobOutcome.Fail<bool>("not_implemented"));

    public Task<JobOutcome<bool>> SetEnabledAsync(CurrentPrincipal principal, Guid jobId, bool enabled, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(JobOutcome.Fail<bool>("not_implemented"));

    public Task<JobOutcome<DateTimeOffset>> RequestRunAsync(CurrentPrincipal principal, Guid jobId, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(JobOutcome.Fail<DateTimeOffset>("not_implemented"));
}

/// <summary>Issue 0109: reads the Jobs of the owner.</summary>
public sealed class QueryJobs(JobSupport support, IBackupJobRepository jobs, IBackupRunRepository runs)
{
    private readonly object[] _dependencies = [support, jobs, runs];

    public Task<JobOutcome<IReadOnlyList<JobView>>> ListAsync(CurrentPrincipal principal, Guid? deviceId, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(JobOutcome.Fail<IReadOnlyList<JobView>>("not_implemented"));

    public Task<JobOutcome<JobView>> GetAsync(CurrentPrincipal principal, Guid jobId, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(JobOutcome.Fail<JobView>("not_implemented"));
}
