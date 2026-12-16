namespace DeviceCloud.Backup.Domain;

/// <summary>The closed catalogue of <c>EndReason</c> (backup.md section 2.3).</summary>
public static class EndReasons
{
    public const string QuotaExceeded = "quota_exceeded";
    public const string SpaceDeleting = "space_deleting";
    public const string DeviceRelinkRequired = "device_relink_required";
    public const string AgentReportedFailure = "agent_reported_failure";
    public const string UserStopped = "user_stopped";
    public const string CancelledBySuperadmin = "cancelled_by_superadmin";
    public const string JobDeleted = "job_deleted";
    public const string DeviceRevoked = "device_revoked";
    public const string UserDeactivated = "user_deactivated";
    public const string Inactive = "inactive";
    public const string MaxDuration = "max_duration";
    public const string ReservationReleased = "reservation_released";
    public const string ServerRestored = "server_restored";

    public static RunState StateOf(string reason) => throw new NotImplementedException();
}

public sealed class BackupRun
{
    public BackupRunId Id => throw new NotImplementedException();
    public BackupJobId JobId => throw new NotImplementedException();
    public DeviceId DeviceId => throw new NotImplementedException();
    public UserId UserId => throw new NotImplementedException();
    public SpaceId SpaceId => throw new NotImplementedException();
    public NodeId DeviceRootNodeId => throw new NotImplementedException();
    public int JobRevision => throw new NotImplementedException();
    public DeleteMode DeleteModeSnapshot => throw new NotImplementedException();
    public RunState State => throw new NotImplementedException();
    public PlanPhase PlanPhase => throw new NotImplementedException();
    public RunTrigger Trigger => throw new NotImplementedException();
    public int ProtocolVersion => throw new NotImplementedException();
    public DateTimeOffset StartedAt => throw new NotImplementedException();
    public DateTimeOffset LastActivityAt => throw new NotImplementedException();
    public DateTimeOffset? FinishedAt => throw new NotImplementedException();
    public string? EndReason => throw new NotImplementedException();
    public bool IsTerminal => throw new NotImplementedException();
    public bool IsActive => throw new NotImplementedException();

    public static BackupRun Open(BackupRunId id, BackupJob job, RunTrigger trigger, int protocolVersion, DateTimeOffset now) =>
        throw new NotImplementedException();

    public void TouchActivity(DateTimeOffset now) => throw new NotImplementedException();
    public void BeginClosing(DateTimeOffset now) => throw new NotImplementedException();
    public void BeginLinking(DateTimeOffset now) => throw new NotImplementedException();
    public void ActivateUploads(DateTimeOffset now) => throw new NotImplementedException();
    public void Complete(bool hasErrors, DateTimeOffset now) => throw new NotImplementedException();
    public void Fail(string endReason, DateTimeOffset now) => throw new NotImplementedException();
    public void Cancel(string endReason, DateTimeOffset now) => throw new NotImplementedException();
    public void Abandon(string endReason, DateTimeOffset now) => throw new NotImplementedException();
}
