using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;
using DomainDeviceId = DeviceCloud.Backup.Domain.DeviceId;

namespace DeviceCloud.Backup.Application.Jobs;

/// <summary>Where a Job copies to once its DeviceRoot is settled.</summary>
public sealed record Placement(Guid SpaceId, Guid TargetFolderId, Guid DeviceRootId, bool Reused, string Path);

/// <summary>The parts of a <see cref="JobDefinition"/> once the domain has validated them.</summary>
public sealed record BuiltDefinition(string Name, string NormalizedName, Schedule Schedule, JobFilters Filters, DeleteMode DeleteMode,
    IReadOnlyList<JobSource> Sources, bool? Enabled);

/// <summary>What the Job use cases share: the owner check, the building of the domain objects, the placement of the DeviceRoot and the audit.</summary>
public sealed class JobSupport(IIdentityQueries identity, IAuthorizationService authorization, IStorageQueries storage, IStorageIngestion ingestion,
    IDeviceRootProvisioning roots, IBackupSettings settings, IAuditLog audit, TimeProvider clock)
{
    public DateTimeOffset Now => clock.GetUtcNow();
    public BackupSettingsSnapshot Settings => settings.Current;

    public JobLimits Limits => new(Settings.MaxSourcesPerJob, Settings.MinIntervalMinutes);

    /// <summary>The Device if it is the principal's and active (<paramref name="requireActive"/>); otherwise a code (a foreign Device is audited as denied).</summary>
    public async Task<(IdentityDeviceSummary? Device, string? Code)> LoadOwnDeviceAsync(CurrentPrincipal principal, Guid deviceId, bool requireActive,
        string operation, string? sourceAddress, CancellationToken ct)
    {
        var device = await identity.GetDeviceSummaryAsync(deviceId, ct);
        if (device is null) return (null, JobErrorCodes.DeviceNotFound);
        if (device.UserId != principal.UserId)
        {
            await DeniedAsync(principal, operation, JobErrorCodes.DeviceNotFound, null, deviceId, sourceAddress, ct);
            return (null, JobErrorCodes.DeviceNotFound);
        }
        if (requireActive && device.Status == IdentityDeviceStatus.Revoked) return (null, JobErrorCodes.DeviceNotActive);
        return (device, null);
    }

    /// <summary>The Device if it is the principal's or belongs to a user they manage (read-only views); anyone else gets <c>device_not_found</c> and an audit.</summary>
    public async Task<(IdentityDeviceSummary? Device, string? Code)> LoadViewableDeviceAsync(CurrentPrincipal principal, IAdministrationScope scope, Guid deviceId,
        string operation, string? sourceAddress, CancellationToken ct)
    {
        var device = await identity.GetDeviceSummaryAsync(deviceId, ct);
        if (device is null) return (null, JobErrorCodes.DeviceNotFound);
        if (device.UserId == principal.UserId || await Runs.RunAccess.ManagesAsync(scope, principal, device.UserId, ct)) return (device, null);
        await DeniedAsync(principal, operation, JobErrorCodes.DeviceNotFound, null, deviceId, sourceAddress, ct);
        return (null, JobErrorCodes.DeviceNotFound);
    }

    /// <summary>Validates and builds the domain objects of a definition; the first violated rule is returned as its code.</summary>
    public (BuiltDefinition? Built, JobOutcome<JobView>? Failure) Build(JobDefinition d, IdentityDevicePlatform platform)
    {
        try
        {
            var name = ingestion.ValidateName(d.Name ?? "");
            if (name is not NameValidationResult.Ok ok) return Failed(BackupErrorCodes.InvalidName);

            var sources = new List<JobSource>();
            foreach (var s in d.Sources ?? [])
            {
                var sourceName = ingestion.ValidateName(s.Name ?? "");
                if (sourceName is not NameValidationResult.Ok sok) return Failed(BackupErrorCodes.InvalidName);
                // The column of the path holds the default maximum, so a higher setting cannot be honoured.
                var reason = ClientPathRule.Check(s.ClientPath, PlatformOf(platform), Math.Min(Settings.PathMaxChars, new PathLimits().PathMaxChars));
                if (reason is not null)
                    return (null, JobOutcome.Fail<JobView>(JobErrorCodes.InvalidClientPath) with { ClientPath = new(s.Name!.Trim(), platform.ToString(), reason) });
                sources.Add(JobSource.Create(s.Name!.Trim(), sok.NormalizedName, s.ClientPath, s.Filters is null ? null : Filters(s.Filters)));
            }
            JobSource.EnsureValidSet(sources, Limits);

            var schedule = d.Schedule.Kind switch
            {
                "interval" => Schedule.Interval(d.Schedule.IntervalMinutes ?? 0, d.Schedule.TimeZone, d.Schedule.WifiOnly, d.Schedule.ChargingOnly, Limits),
                "cron" => Schedule.Cron(d.Schedule.Cron ?? "", d.Schedule.TimeZone, d.Schedule.WifiOnly, d.Schedule.ChargingOnly, Limits),
                _ => throw new BackupDomainException(BackupErrorCodes.InvalidSchedule, "unknown schedule kind"),
            };
            var mode = d.DeleteMode switch
            {
                "keep" => DeleteMode.Keep,
                "propagate" => DeleteMode.Propagate,
                _ => throw new BackupDomainException(JobErrorCodes.InvalidRequest, "unknown delete mode"),
            };
            return (new BuiltDefinition(d.Name!.Trim(), ok.NormalizedName, schedule, d.Filters is null ? JobFilters.None : Filters(d.Filters), mode, sources, d.Enabled), null);
        }
        catch (BackupDomainException e)
        {
            return Failed(e.Code);
        }
    }

    private static (BuiltDefinition?, JobOutcome<JobView>?) Failed(string code) => (null, JobOutcome.Fail<JobView>(code));

    private static ClientPathPlatform PlatformOf(IdentityDevicePlatform platform) => platform switch
    {
        IdentityDevicePlatform.Windows => ClientPathPlatform.Windows,
        IdentityDevicePlatform.Linux => ClientPathPlatform.Linux,
        _ => ClientPathPlatform.Android,
    };

    private static JobFilters Filters(FiltersInput f) => JobFilters.Create(f.Include, f.Exclude, f.MaxFileSizeBytes, f.ExcludeHidden);

    /// <summary>
    /// Authorizes the destination with the session and with the semantics of the Device (before creating anything), settles the DeviceRoot and
    /// authorizes the Device-shaped principal on it (R7). Failures come back as a code; denials are audited.
    /// </summary>
    public async Task<(Placement? Placement, string? Code)> PlaceAsync(CurrentPrincipal principal, Guid deviceId, Guid targetFolderId, string operation,
        Guid? jobId, string? sourceAddress, CancellationToken ct)
    {
        foreach (var action in new[] { NodeActions.BackupManage, NodeActions.Write })
        {
            var code = await CheckAsync(principal, principal, action, targetFolderId, operation, jobId, sourceAddress, ct);
            if (code is not null) return (null, code);
        }

        var location = await storage.GetNodeLocationAsync(targetFolderId, ct);
        if (location is null) return (null, JobErrorCodes.NodeNotFound);

        var deviceShaped = new CurrentPrincipal(PrincipalType.Device, deviceId, principal.UserId, principal.Role, null, null, SessionKind.Device);
        // An OAuthClient Session without a grant reaches nothing (authorization.md 16.1): the check is limited to the folder being asked about.
        var folderOnly = new TokenScope([targetFolderId], [NodeActions.BackupManage, NodeActions.Write]);
        var nonInteractive = new CurrentPrincipal(PrincipalType.User, principal.UserId, principal.UserId, principal.Role, folderOnly, null, SessionKind.OAuthClient);

        Guid? existing = null;
        var rootIds = await storage.ListDeviceRootIdsAsync(deviceId, ct);
        if (rootIds.Count > 0)
        {
            var locations = await storage.GetNodeLocationsManyAsync(rootIds, ct);
            existing = locations.Where(l => l.Value.SpaceId == location.SpaceId).Select(l => (Guid?)l.Key).FirstOrDefault();
        }
        foreach (var action in new[] { NodeActions.BackupManage, NodeActions.Write })
        {
            var code = existing is { } root
                ? await CheckAsync(principal, deviceShaped, action, root, operation, jobId, sourceAddress, ct)
                : await CheckAsync(principal, nonInteractive, action, targetFolderId, operation, jobId, sourceAddress, ct);
            if (code is not null) return (null, code);
        }

        var ensured = await roots.EnsureDeviceRootAsync(principal, deviceId, targetFolderId, ct);
        Guid rootId;
        switch (ensured)
        {
            case DeviceRootResult.Ok ok: rootId = ok.DeviceRootNodeId; break;
            case DeviceRootResult.Denied:
                await DeniedAsync(principal, operation, JobErrorCodes.NodeActionDenied, targetFolderId, jobId ?? deviceId, sourceAddress, ct);
                return (null, JobErrorCodes.NodeActionDenied);
            case DeviceRootResult.Busy: return (null, JobErrorCodes.BackupBusy);
            case DeviceRootResult.Invalid invalid: return (null, invalid.Code);
            default: return (null, JobErrorCodes.NodeActionDenied);
        }

        foreach (var action in new[] { NodeActions.BackupManage, NodeActions.Write })
        {
            var code = await CheckAsync(principal, deviceShaped, action, rootId, operation, jobId, sourceAddress, ct);
            if (code is not null) return (null, code);
        }

        return (new Placement(location.SpaceId, targetFolderId, rootId, existing == rootId, await PathOfAsync(rootId, ct)), null);
    }

    /// <summary>The path of a DeviceRoot as the PWA shows it: the names from the root of the Space down to it, joined by <c>/</c>.</summary>
    public async Task<string> PathOfAsync(Guid nodeId, CancellationToken ct)
    {
        var ancestors = await storage.GetAncestorIdsAsync(nodeId, ct);
        if (ancestors.Count == 0) return "";
        var names = await storage.GetNodeNamesAsync(ancestors, ct);
        return string.Join('/', ancestors.Reverse().Select(id => names.TryGetValue(id, out var n) ? n : ""));
    }

    /// <summary>The path of a Node as <paramref name="principal"/> may see it (storage.md 12.2): the folders it cannot read become <c>…</c>. For views only: the path
    /// that is stored or compared is <see cref="PathOfAsync"/>.</summary>
    public Task<string> TrimmedPathOfAsync(CurrentPrincipal principal, Guid nodeId, CancellationToken ct) =>
        TrimmedPath.OfNodeAsync(storage, nodeId,
            async (id, t) => await authorization.AuthorizeAsync(principal, NodeActions.Read, id, t) is not AuthorizationDecision.Denied,
            name => DisplayText.Clean(name, int.MaxValue), ct);

    private async Task<string?> CheckAsync(CurrentPrincipal audited, CurrentPrincipal asPrincipal, string action, Guid node, string operation, Guid? jobId,
        string? sourceAddress, CancellationToken ct)
    {
        var decision = await authorization.AuthorizeAsync(asPrincipal, action, node, ct);
        if (decision is not AuthorizationDecision.Denied denied) return null;
        if (denied.Reason == DenialReason.NodeNotFound) return JobErrorCodes.NodeNotFound;
        await DeniedAsync(audited, operation, JobErrorCodes.NodeActionDenied, node, jobId, sourceAddress, ct);
        return JobErrorCodes.NodeActionDenied;
    }

    /// <summary>The actor of an audit record: the Device or the Token of the call, or the user.</summary>
    public static AuditPrincipal ActorOf(CurrentPrincipal principal) => principal.Type switch
    {
        PrincipalType.Device => AuditPrincipal.Device(principal.PrincipalId, principal.UserId),
        PrincipalType.Token => AuditPrincipal.Token(principal.PrincipalId, principal.UserId),
        _ => AuditPrincipal.User(principal.UserId),
    };

    public Task DeniedAsync(CurrentPrincipal principal, string operation, string reason, Guid? nodeId, Guid? targetId, string? sourceAddress, CancellationToken ct) =>
        audit.RecordAsync(new AuditRecord(Now, ActorOf(principal), BackupAuditActions.AccessDenied, AuditOutcome.Denied, nodeId, targetId,
            new Dictionary<string, string> { ["reason"] = reason, ["operation"] = operation }, sourceAddress), ct);

    /// <summary>The state of a Node in Storage, or <c>null</c> if it does not exist.</summary>
    public async Task<StorageNodeState?> NodeStateAsync(Guid nodeId, CancellationToken ct) => (await storage.GetNodeLocationAsync(nodeId, ct))?.State;

    /// <summary>Asks Authorization about the action on the Node for the given principal.</summary>
    public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct) =>
        authorization.AuthorizeAsync(principal, action, nodeId, ct);

    /// <summary>Audits a Run action after its commit (backup.md 8.2): node is the DeviceRoot, target the Run; never the free text of the agent.</summary>
    public Task RunAuditAsync(AuditPrincipal actor, string action, Guid deviceRootNodeId, Guid runId, IReadOnlyDictionary<string, string> details, string? sourceAddress,
        CancellationToken ct) =>
        audit.RecordAsync(new AuditRecord(Now, actor, action, AuditOutcome.Succeeded, deviceRootNodeId, runId, details, sourceAddress), ct);

    /// <summary>Audits the cancellation of a Run of another user by the superadmin (Q82): node is the DeviceRoot, target the owner, the Space of the Run.</summary>
    public Task SuperadminCancelAuditAsync(CurrentPrincipal principal, BackupRun run, long reservedBytes, string? sourceAddress, CancellationToken ct) =>
        audit.RecordAsync(new AuditRecord(Now, AuditPrincipal.User(principal.UserId), BackupAuditActions.RunCancelledBySuperadmin, AuditOutcome.Succeeded,
            run.DeviceRootNodeId.Value, run.UserId.Value, new Dictionary<string, string>
            {
                ["runId"] = run.Id.Value.ToString(),
                ["deviceId"] = run.DeviceId.Value.ToString(),
                ["reservedBytes"] = reservedBytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
            }, sourceAddress) { SpaceId = run.SpaceId.Value }, ct);

    /// <summary>Audits a Job change after its commit: the revision and the changed facts, never the client paths.</summary>
    public Task JobAuditAsync(CurrentPrincipal principal, string action, BackupJob job, string? sourceAddress, CancellationToken ct,
        IReadOnlyDictionary<string, string>? extra = null)
    {
        var details = new Dictionary<string, string> { ["revision"] = job.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture), ["name"] = job.Name };
        if (extra is not null) foreach (var (k, v) in extra) details[k] = v;
        return audit.RecordAsync(new AuditRecord(Now, AuditPrincipal.User(principal.UserId), action, AuditOutcome.Succeeded, job.DeviceRootNodeId.Value, job.Id.Value,
            details, sourceAddress), ct);
    }

    /// <summary>Finds a Job of the principal. A Job of someone else (admins and superadmins included) is <c>job_not_found</c> and audited; a missing one is not.</summary>
    public async Task<(BackupJob? Job, string? Code)> FindOwnJobAsync(CurrentPrincipal principal, IBackupJobRepository jobs, Guid jobId, string operation,
        string? sourceAddress, CancellationToken ct)
    {
        var job = await jobs.GetAsync(new BackupJobId(jobId), ct);
        if (job is null || job.IsDeleted) return (null, JobErrorCodes.JobNotFound);
        if (job.OwnerUserId.Value != principal.UserId)
        {
            await DeniedAsync(principal, operation, JobErrorCodes.JobNotFound, null, jobId, sourceAddress, ct);
            return (null, JobErrorCodes.JobNotFound);
        }
        return (job, null);
    }

    /// <summary>Audits a change of the settings of a Device (issue 0179) with the old and new limit.</summary>
    public Task DeviceSettingsAuditAsync(CurrentPrincipal principal, Guid deviceId, string oldValue, string newValue, string? sourceAddress, CancellationToken ct) =>
        audit.RecordAsync(new AuditRecord(Now, ActorOf(principal), BackupAuditActions.DeviceSettingsUpdated, AuditOutcome.Succeeded, null, deviceId,
            new Dictionary<string, string> { ["old"] = oldValue, ["new"] = newValue }, sourceAddress), ct);

    /// <summary>The code for a unique violation raised by the adapter, or <c>null</c> if it is not one of the translated ones.</summary>
    public static string? CodeOf(BackupUniqueViolationException e) => e.Constraint switch
    {
        BackupConstraints.JobName => JobErrorCodes.JobNameTaken,
        BackupConstraints.SourceName => BackupErrorCodes.SourceNameTaken,
        _ => null,
    };

    /// <summary>The checks of name, sources and limit that need the data of the Device; they run inside the transaction, under the Device lock.</summary>
    public async Task<string?> CheckUniquenessAsync(IBackupJobRepository jobs, DomainDeviceId device, NodeId deviceRoot, BuiltDefinition built, BackupJobId? except,
        bool counting, CancellationToken ct)
    {
        if (counting && await jobs.CountActiveByDeviceAsync(device, ct) >= Settings.MaxJobsPerDevice) return JobErrorCodes.JobLimitReached;
        var sameDevice = await jobs.ListByDeviceAsync(device, false, ct);
        if (sameDevice.Any(j => j.Id != except && j.NormalizedName == built.NormalizedName)) return JobErrorCodes.JobNameTaken;
        foreach (var source in built.Sources)
            if (await jobs.SourceNameTakenAsync(device, deviceRoot, source.NormalizedName, except, ct)) return BackupErrorCodes.SourceNameTaken;
        return null;
    }
}
