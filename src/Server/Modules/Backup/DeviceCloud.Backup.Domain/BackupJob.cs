namespace DeviceCloud.Backup.Domain;

/// <summary>The data to create a <see cref="BackupJob"/> (names arrive validated and normalized by the use case, with Storage's rules).</summary>
public sealed record NewBackupJob(BackupJobId Id, DeviceId DeviceId, UserId OwnerUserId, string Name, string NormalizedName, SpaceId SpaceId,
    NodeId TargetFolderNodeId, NodeId DeviceRootNodeId, Schedule Schedule, DeleteMode DeleteMode, JobFilters Filters,
    IReadOnlyList<JobSource> Sources, bool Enabled, UserId Actor, DateTimeOffset Now);

/// <summary>The whole editable part of a Job, applied at once by <see cref="BackupJob.Edit"/> (one revision for the whole edit).</summary>
public sealed record JobEdit(string Name, string NormalizedName, Schedule Schedule, JobFilters Filters, DeleteMode DeleteMode,
    IReadOnlyList<JobSource> Sources, bool? Enabled, (SpaceId Space, NodeId TargetFolder, NodeId DeviceRoot)? Target);

/// <summary>
/// The scheduled copy of a Device (backup.md sections 2.1 and 2.2). Only the owner of the Device changes it; every owner change bumps
/// <see cref="Revision"/> (the agent compares it to know its copy is stale), the system calls do not. A failed change leaves the Job untouched.
/// </summary>
public sealed class BackupJob
{
    private List<JobSource> _sources = [];

    private BackupJob() { } // EF

    public BackupJobId Id { get; private set; }
    public DeviceId DeviceId { get; private set; }
    public UserId OwnerUserId { get; private set; }
    public string Name { get; private set; } = "";
    public string NormalizedName { get; private set; } = "";
    public SpaceId SpaceId { get; private set; }
    public NodeId TargetFolderNodeId { get; private set; }
    public NodeId DeviceRootNodeId { get; private set; }
    public Schedule Schedule { get; private set; } = null!;
    public DeleteMode DeleteMode { get; private set; }
    public JobFilters Filters { get; private set; } = JobFilters.None;
    public IReadOnlyList<JobSource> Sources => _sources;
    public bool Enabled { get; private set; }
    public DateTimeOffset? RunRequestedAt { get; private set; }
    public int Revision { get; private set; }
    public DateTimeOffset? LastSuccessfulRunAt { get; private set; }
    public DateTimeOffset? OverdueSince { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    /// <summary>When the Job was last enabled after being disabled (issue 0125: a reactivated Job is not overdue because of its time disabled).</summary>
    public DateTimeOffset? LastEnabledAt { get; private set; }
    public UserId CreatedByUserId { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public UserId UpdatedByUserId { get; private set; }
    public DateTimeOffset? DeletedAt { get; private set; }
    public bool IsDeleted => DeletedAt is not null;

    public static BackupJob Create(NewBackupJob job, JobLimits? limits = null)
    {
        JobSource.EnsureValidSet(job.Sources, limits ?? new JobLimits());
        return new BackupJob
        {
            Id = job.Id, DeviceId = job.DeviceId, OwnerUserId = job.OwnerUserId, Name = job.Name, NormalizedName = job.NormalizedName,
            SpaceId = job.SpaceId, TargetFolderNodeId = job.TargetFolderNodeId, DeviceRootNodeId = job.DeviceRootNodeId, Schedule = job.Schedule,
            DeleteMode = job.DeleteMode, Filters = job.Filters, _sources = [.. job.Sources], Enabled = job.Enabled, Revision = 1,
            CreatedAt = job.Now, CreatedByUserId = job.Actor, UpdatedAt = job.Now, UpdatedByUserId = job.Actor,
        };
    }

    public void Rename(UserId actor, string name, string normalizedName, DateTimeOffset now)
    {
        Guard(actor);
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(normalizedName))
            throw new BackupDomainException(BackupErrorCodes.InvalidName, "the name of the Job is empty");
        (Name, NormalizedName) = (name, normalizedName);
        Touch(actor, now);
    }

    public void ChangeSchedule(UserId actor, Schedule schedule, DateTimeOffset now)
    {
        Guard(actor);
        Schedule = schedule;
        Touch(actor, now);
    }

    public void ChangeFilters(UserId actor, JobFilters filters, DateTimeOffset now)
    {
        Guard(actor);
        Filters = filters;
        Touch(actor, now);
    }

    public void ChangeDeleteMode(UserId actor, DeleteMode mode, DateTimeOffset now)
    {
        Guard(actor);
        DeleteMode = mode;
        Touch(actor, now);
    }

    public void ReplaceSources(UserId actor, IReadOnlyList<JobSource> sources, DateTimeOffset now, JobLimits? limits = null)
    {
        Guard(actor);
        JobSource.EnsureValidSet(sources, limits ?? new JobLimits());
        _sources = [.. sources];
        Touch(actor, now);
    }

    public void ChangeTarget(UserId actor, SpaceId space, NodeId targetFolder, NodeId deviceRoot, DateTimeOffset now)
    {
        Guard(actor);
        (SpaceId, TargetFolderNodeId, DeviceRootNodeId) = (space, targetFolder, deviceRoot);
        Touch(actor, now);
    }

    /// <summary>
    /// Applies an edit of the owner (backup.md 7.1, <c>PUT</c>): validates everything first, so a failed edit leaves the Job untouched, and bumps
    /// <see cref="Revision"/> once if anything changed. Returns whether something changed.
    /// </summary>
    public bool Edit(UserId actor, JobEdit edit, DateTimeOffset now, JobLimits? limits = null)
    {
        Guard(actor);
        if (string.IsNullOrWhiteSpace(edit.Name) || string.IsNullOrWhiteSpace(edit.NormalizedName))
            throw new BackupDomainException(BackupErrorCodes.InvalidName, "the name of the Job is empty");
        JobSource.EnsureValidSet(edit.Sources, limits ?? new JobLimits());

        var changed = false;
        if (Name != edit.Name || NormalizedName != edit.NormalizedName) { (Name, NormalizedName) = (edit.Name, edit.NormalizedName); changed = true; }
        if (Schedule != edit.Schedule) { Schedule = edit.Schedule; changed = true; }
        if (Filters != edit.Filters) { Filters = edit.Filters; changed = true; }
        if (DeleteMode != edit.DeleteMode) { DeleteMode = edit.DeleteMode; changed = true; }
        if (!_sources.SequenceEqual(edit.Sources)) { _sources = [.. edit.Sources]; changed = true; }
        if (edit.Enabled is { } enabled && enabled != Enabled) { Enabled = enabled; if (enabled) LastEnabledAt = now; changed = true; }
        if (edit.Target is { } t && (SpaceId, TargetFolderNodeId, DeviceRootNodeId) != (t.Space, t.TargetFolder, t.DeviceRoot))
        {
            (SpaceId, TargetFolderNodeId, DeviceRootNodeId) = (t.Space, t.TargetFolder, t.DeviceRoot);
            changed = true;
        }
        if (changed) Touch(actor, now);
        return changed;
    }

    public void Enable(UserId actor, DateTimeOffset now) => SetEnabled(actor, true, now);

    public void Disable(UserId actor, DateTimeOffset now) => SetEnabled(actor, false, now);

    public void RequestRun(UserId actor, DateTimeOffset now)
    {
        Guard(actor);
        RunRequestedAt = now;
        Touch(actor, now);
    }

    /// <summary>Soft delete: the row stays for the history of its Runs.</summary>
    public void Delete(UserId actor, DateTimeOffset now)
    {
        Guard(actor);
        Enabled = false;
        DeletedAt = now;
        Touch(actor, now);
    }

    /// <summary>The agent has taken the "run now" request (system call: no revision bump).</summary>
    public void ConsumeRunRequest() => RunRequestedAt = null;

    public void RecordSuccessfulRun(DateTimeOffset at)
    {
        LastSuccessfulRunAt = at;
        OverdueSince = null;
    }

    public void MarkOverdue(DateTimeOffset since) => OverdueSince ??= since;

    /// <summary>Issue 0125: the instant the overdue time counts from, the latest of the last successful Run, the creation and the last activation.</summary>
    public DateTimeOffset OverdueReference => new[] { LastSuccessfulRunAt ?? CreatedAt, CreatedAt, LastEnabledAt ?? CreatedAt }.Max();

    /// <summary>Issue 0125 (Q78): whether more than <paramref name="factor"/> nominal intervals have gone by since <see cref="OverdueReference"/>.</summary>
    public bool IsOverdue(DateTimeOffset now, int factor) => now - OverdueReference > factor * Schedule.NominalInterval(now);

    private void SetEnabled(UserId actor, bool enabled, DateTimeOffset now)
    {
        Guard(actor);
        if (Enabled == enabled) return;
        Enabled = enabled;
        if (enabled) LastEnabledAt = now;
        Touch(actor, now);
    }

    private void Guard(UserId actor)
    {
        if (actor != OwnerUserId || IsDeleted) throw new BackupDomainException(BackupErrorCodes.NotOwner, "only the owner changes an existing Job");
    }

    private void Touch(UserId actor, DateTimeOffset now)
    {
        Revision++;
        UpdatedAt = now;
        UpdatedByUserId = actor;
    }
}
