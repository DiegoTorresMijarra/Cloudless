using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DomainDeviceId = DeviceCloud.Backup.Domain.DeviceId;
using DomainUserId = DeviceCloud.Backup.Domain.UserId;

namespace DeviceCloud.Backup.Application.Jobs;

/// <summary>Issue 0109: creates a Job from an interactive Session (backup.md 6.1).</summary>
public sealed class CreateJob(JobSupport support, IBackupJobRepository jobs, IBackupUnitOfWork unitOfWork, IBackupDeviceLock deviceLock)
{
    private const string Operation = "jobs.create";

    public async Task<JobOutcome<JobView>> ExecuteAsync(CurrentPrincipal principal, CreateJobCommand command, string? sourceAddress, CancellationToken ct)
    {
        var (device, code) = await support.LoadOwnDeviceAsync(principal, command.DeviceId, true, Operation, sourceAddress, ct);
        if (device is null) return JobOutcome.Fail<JobView>(code!);

        var (built, invalid) = support.Build(command.Definition, device.Platform);
        if (built is null) return invalid!;

        var (placement, placementCode) = await support.PlaceAsync(principal, command.DeviceId, command.Definition.TargetFolderId, Operation, null, sourceAddress, ct);
        if (placement is null) return JobOutcome.Fail<JobView>(placementCode!);

        var owner = new DomainUserId(principal.UserId);
        var deviceId = new DomainDeviceId(command.DeviceId);
        var root = new NodeId(placement.DeviceRootId);
        JobOutcome<BackupJob> stored;
        try
        {
            stored = await unitOfWork.ExecuteAsync(async t =>
            {
                await deviceLock.AcquireAsync(deviceId, t);
                var taken = await support.CheckUniquenessAsync(jobs, deviceId, root, built, null, true, t);
                if (taken is not null) return JobOutcome.Fail<BackupJob>(taken);
                var job = BackupJob.Create(new NewBackupJob(BackupJobId.New(), deviceId, owner, built.Name, built.NormalizedName, new SpaceId(placement.SpaceId),
                    new NodeId(placement.TargetFolderId), root, built.Schedule, built.DeleteMode, built.Filters, built.Sources, built.Enabled ?? true, owner,
                    support.Now), support.Limits);
                await jobs.AddAsync(job, t);
                return JobOutcome.Ok(job);
            }, ct);
        }
        catch (BackupUniqueViolationException e) when (JobSupport.CodeOf(e) is { } translated)
        {
            return JobOutcome.Fail<JobView>(translated);
        }

        if (!stored.IsOk) return JobOutcome.Fail<JobView>(stored.Code!);
        await support.JobAuditAsync(principal, BackupAuditActions.JobCreated, stored.Value!, sourceAddress, CancellationToken.None,
            new Dictionary<string, string> { ["deviceId"] = command.DeviceId.ToString(), ["deviceRootReused"] = placement.Reused ? "true" : "false" });
        return JobOutcome.Ok(JobView.Of(stored.Value!, placement.Path, placement.Reused, null));
    }
}

/// <summary>Issue 0109: edits a Job; <c>expectedRevision</c> comes from <c>If-Match</c> (null: absent).</summary>
public sealed class UpdateJob(JobSupport support, IBackupJobRepository jobs, IBackupUnitOfWork unitOfWork, IBackupDeviceLock deviceLock)
{
    private const string Operation = "jobs.update";

    public async Task<JobOutcome<JobView>> ExecuteAsync(CurrentPrincipal principal, Guid jobId, long? expectedRevision, JobDefinition definition, string? sourceAddress, CancellationToken ct)
    {
        var (current, code) = await support.FindOwnJobAsync(principal, jobs, jobId, Operation, sourceAddress, ct);
        if (current is null) return JobOutcome.Fail<JobView>(code!);
        var (device, deviceCode) = await support.LoadOwnDeviceAsync(principal, current.DeviceId.Value, true, Operation, sourceAddress, ct);
        if (device is null) return JobOutcome.Fail<JobView>(deviceCode!);
        if (expectedRevision is null) return JobOutcome.Fail<JobView>(JobErrorCodes.RevisionRequired);
        if (expectedRevision != current.Revision) return JobOutcome.Fail<JobView>(JobErrorCodes.RevisionMismatch);

        var (built, invalid) = support.Build(definition, device.Platform);
        if (built is null) return invalid!;

        Placement? placement = null;
        var targetChanged = current.TargetFolderNodeId.Value != definition.TargetFolderId;
        if (targetChanged)
        {
            string? placementCode;
            (placement, placementCode) = await support.PlaceAsync(principal, current.DeviceId.Value, definition.TargetFolderId, Operation, jobId, sourceAddress, ct);
            if (placement is null) return JobOutcome.Fail<JobView>(placementCode!);
        }

        var actor = new DomainUserId(principal.UserId);
        JobOutcome<BackupJob> stored;
        try
        {
            stored = await unitOfWork.ExecuteAsync(async t =>
            {
                await deviceLock.AcquireAsync(current.DeviceId, t);
                var job = await jobs.GetAsync(current.Id, t);
                if (job is null || job.IsDeleted) return JobOutcome.Fail<BackupJob>(JobErrorCodes.JobNotFound);
                if (job.Revision != expectedRevision) return JobOutcome.Fail<BackupJob>(JobErrorCodes.RevisionMismatch);
                var root = placement is null ? job.DeviceRootNodeId : new NodeId(placement.DeviceRootId);
                var taken = await support.CheckUniquenessAsync(jobs, job.DeviceId, root, built, job.Id, false, t);
                if (taken is not null) return JobOutcome.Fail<BackupJob>(taken);
                var edit = new JobEdit(built.Name, built.NormalizedName, built.Schedule, built.Filters, built.DeleteMode, built.Sources, built.Enabled,
                    placement is null ? null : (new SpaceId(placement.SpaceId), new NodeId(placement.TargetFolderId), root));
                if (job.Edit(actor, edit, support.Now, support.Limits)) await jobs.UpdateAsync(job, t);
                return JobOutcome.Ok(job);
            }, ct);
        }
        catch (BackupUniqueViolationException e) when (JobSupport.CodeOf(e) is { } translated)
        {
            return JobOutcome.Fail<JobView>(translated);
        }
        catch (BackupConcurrencyException)
        {
            return JobOutcome.Fail<JobView>(JobErrorCodes.RevisionMismatch);
        }
        catch (BackupDomainException e)
        {
            return JobOutcome.Fail<JobView>(e.Code == BackupErrorCodes.NotOwner ? JobErrorCodes.JobNotFound : e.Code);
        }

        if (!stored.IsOk) return JobOutcome.Fail<JobView>(stored.Code!);
        var job = stored.Value!;
        await support.JobAuditAsync(principal, BackupAuditActions.JobUpdated, job, sourceAddress, CancellationToken.None,
            new Dictionary<string, string> { ["enabled"] = job.Enabled ? "true" : "false" });
        var path = await support.PathOfAsync(job.DeviceRootNodeId.Value, CancellationToken.None);
        return JobOutcome.Ok(JobView.Of(job, placement?.Path ?? path, placement?.Reused ?? true, null));
    }
}

/// <summary>Issue 0109: delete, enable, disable and run-now of a Job.</summary>
public sealed class ManageJob(JobSupport support, IBackupJobRepository jobs, IBackupUnitOfWork unitOfWork, IBackupRunRepository runs, RunTerminator terminator)
{
    /// <summary>Deletes the Job and, in the same transaction, ends its active Run as <c>job_deleted</c>; the cleanup of the Run follows the commit.</summary>
    public async Task<JobOutcome<bool>> DeleteAsync(CurrentPrincipal principal, Guid jobId, string? sourceAddress, CancellationToken ct)
    {
        RunEnding? ending = null;
        var outcome = await ChangeAsync(principal, jobId, "jobs.delete", BackupAuditActions.JobDeleted, false, (job, actor, now) => job.Delete(actor, now), sourceAddress, ct,
            async (job, t) =>
            {
                var active = await runs.FindActiveByJobAsync(job.Id, t);
                ending = active is null ? null : await terminator.EndInTransactionAsync(active.Id, EndReasons.JobDeleted, t);
            });
        if (outcome.IsOk && ending is not null) await terminator.FinishAsync(ending, JobSupport.ActorOf(principal), sourceAddress);
        return outcome;
    }

    public Task<JobOutcome<bool>> SetEnabledAsync(CurrentPrincipal principal, Guid jobId, bool enabled, string? sourceAddress, CancellationToken ct) =>
        ChangeAsync(principal, jobId, enabled ? "jobs.enable" : "jobs.disable", enabled ? BackupAuditActions.JobEnabled : BackupAuditActions.JobDisabled, false,
            (job, actor, now) => { if (enabled) job.Enable(actor, now); else job.Disable(actor, now); }, sourceAddress, ct);

    public async Task<JobOutcome<DateTimeOffset>> RequestRunAsync(CurrentPrincipal principal, Guid jobId, string? sourceAddress, CancellationToken ct)
    {
        if (AiAccess.IsAi(principal) && await CheckAiRunAsync(principal, jobId, sourceAddress, ct) is { } refusal)
            return JobOutcome.Fail<DateTimeOffset>(refusal);
        var requestedAt = default(DateTimeOffset);
        var outcome = await ChangeAsync(principal, jobId, "jobs.run_now", BackupAuditActions.JobRunRequested, true, (job, actor, now) =>
        {
            job.RequestRun(actor, now);
            requestedAt = now;
        }, sourceAddress, ct);
        return outcome.IsOk ? JobOutcome.Ok(requestedAt) : JobOutcome.Fail<DateTimeOffset>(outcome.Code!);
    }

    /// <summary>An AI asks for a run only with <c>backup.manage</c> on the DeviceRoot, checked before anything about the Job is told (mcp.md 4).</summary>
    private async Task<string?> CheckAiRunAsync(CurrentPrincipal principal, Guid jobId, string? sourceAddress, CancellationToken ct)
    {
        const string operation = "jobs.run_now";
        var (job, code) = await support.FindOwnJobAsync(principal, jobs, jobId, operation, sourceAddress, ct);
        if (job is null) return code;
        var root = job.DeviceRootNodeId.Value;
        if (await support.AuthorizeAsync(principal, NodeActions.BackupManage, root, ct) is not AuthorizationDecision.Denied denied) return null;
        // The rule of the 404 (mcp.md 7.1): a DeviceRoot that the AI cannot read hides its Job; with read, the action is denied.
        var refusal = await support.AuthorizeAsync(principal, NodeActions.Read, root, ct) is AuthorizationDecision.Allowed
            ? JobErrorCodes.NodeActionDenied : JobErrorCodes.JobNotFound;
        await support.DeniedAsync(principal, operation, refusal, root, jobId, sourceAddress, ct);
        return refusal;
    }

    private async Task<JobOutcome<bool>> ChangeAsync(CurrentPrincipal principal, Guid jobId, string operation, string auditAction, bool needsActiveJob,
        Action<BackupJob, DomainUserId, DateTimeOffset> change, string? sourceAddress, CancellationToken ct,
        Func<BackupJob, CancellationToken, Task>? inTransaction = null)
    {
        var (found, code) = await support.FindOwnJobAsync(principal, jobs, jobId, operation, sourceAddress, ct);
        if (found is null) return JobOutcome.Fail<bool>(code!);
        if (needsActiveJob)
        {
            if (!found.Enabled) return JobOutcome.Fail<bool>(JobErrorCodes.JobDisabled);
            var (device, deviceCode) = await support.LoadOwnDeviceAsync(principal, found.DeviceId.Value, true, operation, sourceAddress, ct);
            if (device is null) return JobOutcome.Fail<bool>(deviceCode!);
        }

        BackupJob? changed;
        try
        {
            changed = await unitOfWork.ExecuteAsync<BackupJob?>(async t =>
            {
                var job = await jobs.GetAsync(found.Id, t);
                if (job is null || job.IsDeleted) return null;
                if (needsActiveJob && !job.Enabled) return job;
                change(job, new DomainUserId(principal.UserId), support.Now);
                await jobs.UpdateAsync(job, t);
                if (inTransaction is not null) await inTransaction(job, t);
                return job;
            }, ct);
        }
        catch (BackupDomainException e) when (e.Code == BackupErrorCodes.NotOwner)
        {
            return JobOutcome.Fail<bool>(JobErrorCodes.JobNotFound);
        }

        if (changed is null) return JobOutcome.Fail<bool>(JobErrorCodes.JobNotFound);
        if (needsActiveJob && !changed.Enabled) return JobOutcome.Fail<bool>(JobErrorCodes.JobDisabled);
        await support.JobAuditAsync(principal, auditAction, changed, sourceAddress, CancellationToken.None);
        return JobOutcome.Ok(true);
    }
}

/// <summary>Issue 0109: reads the Jobs of the owner.</summary>
public sealed class QueryJobs(JobSupport support, IBackupJobRepository jobs, IBackupRunRepository runs, DeviceCloud.Authorization.Contracts.IAdministrationScope scope,
    DeviceCloud.Authorization.Contracts.IAuthorizationQueries authorization)
{
    /// <summary>
    /// The Jobs of the principal or, with <paramref name="userId"/>, of a user they manage (client paths hidden); otherwise <c>user_not_manageable</c>.
    /// An AI credential gets only the Jobs whose DeviceRoot it can read, without client paths nor the path of the DeviceRoot (backup.md 17.1).
    /// </summary>
    public async Task<JobOutcome<IReadOnlyList<JobView>>> ListAsync(CurrentPrincipal principal, Guid? deviceId, Guid? userId, string? sourceAddress, CancellationToken ct)
    {
        var target = userId ?? principal.UserId;
        var foreign = target != principal.UserId;
        if (foreign && !await RunAccess.ManagesAsync(scope, principal, target, ct))
        {
            await support.DeniedAsync(principal, "backup.jobs.list", JobErrorCodes.UserNotManageable, null, target, sourceAddress, ct);
            return JobOutcome.Fail<IReadOnlyList<JobView>>(JobErrorCodes.UserNotManageable);
        }

        var ai = AiAccess.IsAi(principal);
        if (ai && deviceId is { } own)
        {
            var (_, code) = await support.LoadOwnDeviceAsync(principal, own, false, "backup.jobs.list", sourceAddress, ct);
            if (code is not null) return JobOutcome.Fail<IReadOnlyList<JobView>>(code);
        }

        IReadOnlyList<BackupJob> list;
        if (deviceId is { } id)
        {
            // Another user's Device (or one that does not exist) lists as empty: the answer does not reveal it.
            var owner = new DomainUserId(target);
            list = (await jobs.ListByDeviceAsync(new DomainDeviceId(id), false, ct)).Where(j => j.OwnerUserId == owner).ToList();
        }
        else
        {
            list = await jobs.ListByOwnerAsync(new DomainUserId(target), ct);
        }

        if (ai)
        {
            var readable = await AiAccess.ReadableRootsAsync(authorization, principal, list.Select(j => j.DeviceRootNodeId.Value), ct);
            list = list.Where(j => readable.Contains(j.DeviceRootNodeId.Value)).ToList();
        }

        var latest = (await runs.ListLatestByJobsAsync(list.Select(j => j.Id).ToList(), ct)).ToDictionary(r => r.JobId);
        var views = new List<JobView>(list.Count);
        var paths = new Dictionary<Guid, string>();
        foreach (var job in list)
        {
            var root = job.DeviceRootNodeId.Value;
            // The names of the folders above the DeviceRoot may be outside what an AI credential reads.
            if (!paths.TryGetValue(root, out var path))
                paths[root] = path = ai ? await support.TrimmedPathOfAsync(principal, root, ct) : await support.PathOfAsync(root, ct);
            var view = JobView.Of(job, path, true, Summary(latest.GetValueOrDefault(job.Id)));
            views.Add(foreign || ai ? Hidden(view) : view);
        }
        return JobOutcome.Ok<IReadOnlyList<JobView>>(views);
    }

    /// <summary>The Job to its owner; to an admin who manages the owner (or the superadmin) without the client paths; otherwise <c>job_not_found</c>. To an AI credential, the
    /// Jobs of its user whose DeviceRoot it can read, without client paths and with the path of the DeviceRoot trimmed to
    /// what it can read.</summary>
    public async Task<JobOutcome<JobView>> GetAsync(CurrentPrincipal principal, Guid jobId, string? sourceAddress, CancellationToken ct)
    {
        var job = await jobs.GetAsync(new BackupJobId(jobId), ct);
        if (job is not null && !job.IsDeleted && job.OwnerUserId.Value != principal.UserId
            && await RunAccess.ManagesAsync(scope, principal, job.OwnerUserId.Value, ct))
            return JobOutcome.Ok(Hidden(JobView.Of(job, await support.PathOfAsync(job.DeviceRootNodeId.Value, ct), true, await LastRunAsync(job, ct))));

        var (own, code) = await support.FindOwnJobAsync(principal, jobs, jobId, "jobs.get", sourceAddress, ct);
        if (own is null) return JobOutcome.Fail<JobView>(code!);
        if (AiAccess.IsAi(principal))
        {
            var root = own.DeviceRootNodeId.Value;
            if (await support.AuthorizeAsync(principal, DeviceCloud.Authorization.Contracts.NodeActions.Read, root, ct) is not DeviceCloud.Authorization.Contracts.AuthorizationDecision.Allowed)
            {
                await support.DeniedAsync(principal, "jobs.get", JobErrorCodes.JobNotFound, root, jobId, sourceAddress, ct);
                return JobOutcome.Fail<JobView>(JobErrorCodes.JobNotFound);
            }
            return JobOutcome.Ok(Hidden(JobView.Of(own, await support.TrimmedPathOfAsync(principal, root, ct), true, await LastRunAsync(own, ct))));
        }
        return JobOutcome.Ok(JobView.Of(own, await support.PathOfAsync(own.DeviceRootNodeId.Value, ct), true, await LastRunAsync(own, ct)));
    }

    private static JobView Hidden(JobView v) => v with { Sources = [.. v.Sources.Select(s => s with { ClientPath = "" })], ClientPathsHidden = true };

    private async Task<LastRunSummary?> LastRunAsync(BackupJob job, CancellationToken ct)
    {
        var page = await runs.ListByJobAsync(job.Id, new RunQuery(Limit: 1), ct);
        return Summary(page.Items.FirstOrDefault());
    }

    private static LastRunSummary? Summary(BackupRun? run) =>
        run is null ? null : new LastRunSummary(run.Id.Value, JobView.Snake(run.State), run.StartedAt, run.FinishedAt);
}
