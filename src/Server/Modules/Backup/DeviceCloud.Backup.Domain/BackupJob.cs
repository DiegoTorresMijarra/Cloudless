namespace DeviceCloud.Backup.Domain;

/// <summary>The data to create a <see cref="BackupJob"/> (names arrive validated and normalized by the use case, with Storage's rules).</summary>
public sealed record NewBackupJob(BackupJobId Id, DeviceId DeviceId, UserId OwnerUserId, string Name, string NormalizedName, SpaceId SpaceId,
    NodeId TargetFolderNodeId, NodeId DeviceRootNodeId, Schedule Schedule, DeleteMode DeleteMode, JobFilters Filters,
    IReadOnlyList<JobSource> Sources, bool Enabled, UserId Actor, DateTimeOffset Now);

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

    private void SetEnabled(UserId actor, bool enabled, DateTimeOffset now)
    {
        Guard(actor);
        if (Enabled == enabled) return;
        Enabled = enabled;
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
