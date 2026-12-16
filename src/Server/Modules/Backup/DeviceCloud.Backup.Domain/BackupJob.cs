namespace DeviceCloud.Backup.Domain;

public sealed record NewBackupJob(BackupJobId Id, DeviceId DeviceId, UserId OwnerUserId, string Name, string NormalizedName, SpaceId SpaceId,
    NodeId TargetFolderNodeId, NodeId DeviceRootNodeId, Schedule Schedule, DeleteMode DeleteMode, JobFilters Filters,
    IReadOnlyList<JobSource> Sources, bool Enabled, UserId Actor, DateTimeOffset Now);

public sealed class BackupJob
{
    public BackupJobId Id => throw new NotImplementedException();
    public DeviceId DeviceId => throw new NotImplementedException();
    public UserId OwnerUserId => throw new NotImplementedException();
    public string Name => throw new NotImplementedException();
    public string NormalizedName => throw new NotImplementedException();
    public SpaceId SpaceId => throw new NotImplementedException();
    public NodeId TargetFolderNodeId => throw new NotImplementedException();
    public NodeId DeviceRootNodeId => throw new NotImplementedException();
    public Schedule Schedule => throw new NotImplementedException();
    public DeleteMode DeleteMode => throw new NotImplementedException();
    public JobFilters Filters => throw new NotImplementedException();
    public IReadOnlyList<JobSource> Sources => throw new NotImplementedException();
    public bool Enabled => throw new NotImplementedException();
    public DateTimeOffset? RunRequestedAt => throw new NotImplementedException();
    public int Revision => throw new NotImplementedException();
    public DateTimeOffset? LastSuccessfulRunAt => throw new NotImplementedException();
    public DateTimeOffset? OverdueSince => throw new NotImplementedException();
    public DateTimeOffset CreatedAt => throw new NotImplementedException();
    public UserId CreatedByUserId => throw new NotImplementedException();
    public DateTimeOffset UpdatedAt => throw new NotImplementedException();
    public UserId UpdatedByUserId => throw new NotImplementedException();
    public DateTimeOffset? DeletedAt => throw new NotImplementedException();
    public bool IsDeleted => throw new NotImplementedException();

    public static BackupJob Create(NewBackupJob job, JobLimits? limits = null) => throw new NotImplementedException();
    public void Rename(UserId actor, string name, string normalizedName, DateTimeOffset now) => throw new NotImplementedException();
    public void ChangeSchedule(UserId actor, Schedule schedule, DateTimeOffset now) => throw new NotImplementedException();
    public void ChangeFilters(UserId actor, JobFilters filters, DateTimeOffset now) => throw new NotImplementedException();
    public void ChangeDeleteMode(UserId actor, DeleteMode mode, DateTimeOffset now) => throw new NotImplementedException();
    public void ReplaceSources(UserId actor, IReadOnlyList<JobSource> sources, DateTimeOffset now, JobLimits? limits = null) =>
        throw new NotImplementedException();
    public void ChangeTarget(UserId actor, SpaceId space, NodeId targetFolder, NodeId deviceRoot, DateTimeOffset now) =>
        throw new NotImplementedException();
    public void Enable(UserId actor, DateTimeOffset now) => throw new NotImplementedException();
    public void Disable(UserId actor, DateTimeOffset now) => throw new NotImplementedException();
    public void RequestRun(UserId actor, DateTimeOffset now) => throw new NotImplementedException();
    public void Delete(UserId actor, DateTimeOffset now) => throw new NotImplementedException();
    public void ConsumeRunRequest() => throw new NotImplementedException();
    public void RecordSuccessfulRun(DateTimeOffset at) => throw new NotImplementedException();
    public void MarkOverdue(DateTimeOffset since) => throw new NotImplementedException();
}
