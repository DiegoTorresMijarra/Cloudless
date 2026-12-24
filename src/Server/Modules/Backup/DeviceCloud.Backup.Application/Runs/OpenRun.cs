using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>Issue 0111: opens a Run of a Job of the Device, or resumes the active one (protocolo-backup.md 4.3, backup.md 6.3).</summary>
public sealed class OpenRun(JobSupport support, IBackupJobRepository jobs, IBackupRunRepository runs, IBackupUnitOfWork unitOfWork, IBackupDeviceLock deviceLock, RunTerminator terminator, IRunPlanRepository plan)
{
    private const string Operation = "runs.open";
    private const int ProtocolVersion = 1;

    private sealed record Opened(string? Code, BackupRun? Run, bool Created, RunEnding? Relinked);

    public async Task<JobOutcome<RunView>> OpenAsync(CurrentPrincipal principal, OpenRunCommand command, string? sourceAddress, CancellationToken ct)
    {
        var trigger = command.Trigger switch { "manual" => RunTrigger.Manual, "scheduled" => RunTrigger.Scheduled, _ => (RunTrigger?)null };
        if (trigger is null) return JobOutcome.Fail<RunView>(JobErrorCodes.InvalidRequest);
        var deviceId = principal.PrincipalId;

        var job = await jobs.GetAsync(new BackupJobId(command.JobId), ct);
        if (job is null || job.IsDeleted) return JobOutcome.Fail<RunView>(JobErrorCodes.JobNotFound);
        if (job.DeviceId.Value != deviceId)
        {
            await support.DeniedAsync(principal, Operation, JobErrorCodes.JobNotFound, null, command.JobId, sourceAddress, ct);
            return JobOutcome.Fail<RunView>(JobErrorCodes.JobNotFound);
        }
        if (!job.Enabled) return JobOutcome.Fail<RunView>(JobErrorCodes.JobDisabled);

        var (device, deviceCode) = await support.LoadOwnDeviceAsync(principal, deviceId, true, Operation, sourceAddress, ct);
        if (device is null) return JobOutcome.Fail<RunView>(deviceCode!);

        var root = job.DeviceRootNodeId.Value;
        if (await support.NodeStateAsync(root, ct) is not StorageNodeState.Active) return JobOutcome.Fail<RunView>(JobErrorCodes.JobTargetUnavailable);
        var decision = await support.AuthorizeAsync(principal, NodeActions.BackupManage, root, ct);
        if (decision is AuthorizationDecision.Denied denied)
        {
            if (denied.Reason == DenialReason.NodeNotFound) return JobOutcome.Fail<RunView>(JobErrorCodes.JobTargetUnavailable);
            await support.DeniedAsync(principal, Operation, JobErrorCodes.JobNotAuthorized, root, command.JobId, sourceAddress, ct);
            return JobOutcome.Fail<RunView>(JobErrorCodes.JobNotAuthorized);
        }

        var opened = await unitOfWork.ExecuteAsync(t => TryOpenAsync(job.Id, new DeviceId(deviceId), trigger.Value, device.RelinkedAt, t), ct);
        if (opened.Relinked is { } relinked)
            await terminator.FinishAsync(relinked, AuditPrincipal.System, sourceAddress, ct);
        if (opened.Code is not null) return JobOutcome.Fail<RunView>(opened.Code);

        var run = opened.Run!;
        if (opened.Created)
            await support.RunAuditAsync(JobSupport.ActorOf(principal), BackupAuditActions.RunStarted, root, run.Id.Value,
                new Dictionary<string, string> { ["jobId"] = job.Id.Value.ToString(), ["trigger"] = command.Trigger }, sourceAddress, ct);
        var view = RunViews.Of(run, !opened.Created, opened.Created);
        if (!opened.Created)
        {
            // The device decides from these whether it can go on with a plan it has no record of.
            var received = await plan.GetClosingTotalsAsync(run.Id, ct);
            view = view with { AcceptedBatches = received.Batches, AcceptedEntries = received.Entries };
        }

        return JobOutcome.Ok(view);
    }

    /// <summary>Under the Device lock: the resume, the daily count and the insert, in one transaction (backup.md 6.3).</summary>
    private async Task<Opened> TryOpenAsync(BackupJobId jobId, DeviceId deviceId, RunTrigger trigger, DateTimeOffset? relinkedAt, CancellationToken t)
    {
        await deviceLock.AcquireAsync(deviceId, t);
        var job = await jobs.GetAsync(jobId, t);
        if (job is null || job.IsDeleted) return new Opened(JobErrorCodes.JobNotFound, null, false, null);
        if (!job.Enabled) return new Opened(JobErrorCodes.JobDisabled, null, false, null);

        RunEnding? relinked = null;
        var active = await runs.FindActiveByJobAsync(jobId, t);
        if (active is not null && relinkedAt is { } at && active.StartedAt < at)
        {
            relinked = await terminator.EndInTransactionAsync(active.Id, EndReasons.DeviceRelinkRequired, t);
            active = null;
        }
        if (active is not null) return new Opened(null, active, false, relinked);

        var now = support.Now;
        if (await runs.CountStartedSinceAsync(deviceId, now.AddHours(-24), t) >= support.Settings.MaxRunsPerDevicePerDay)
            return new Opened(JobErrorCodes.RunLimitExceeded, null, false, relinked);

        if (trigger == RunTrigger.Manual || job.RunRequestedAt is not null)
        {
            job.ConsumeRunRequest();
            await jobs.UpdateAsync(job, t);
        }

        var run = BackupRun.Open(BackupRunId.New(), job, trigger, ProtocolVersion, now);
        var inserted = await runs.TryAddAsync(run, t);
        if (!inserted.Inserted) return new Opened(null, inserted.Existing, false, relinked);

        return new Opened(null, run, true, relinked);
    }
}
