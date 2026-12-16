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

    /// <summary>The terminal state a reason leads to.</summary>
    public static RunState StateOf(string reason) => reason switch
    {
        QuotaExceeded or SpaceDeleting or DeviceRelinkRequired or AgentReportedFailure => RunState.Failed,
        UserStopped or CancelledBySuperadmin or JobDeleted or DeviceRevoked or UserDeactivated => RunState.Cancelled,
        Inactive or MaxDuration or ReservationReleased or ServerRestored => RunState.Abandoned,
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "unknown end reason"),
    };
}

/// <summary>
/// One attempt to copy a Job (backup.md section 2.3). It starts in Planning(Open); the plan closes (Closing), links (Linking) and uploads
/// are activated (Uploading); it ends in one of five terminal states, which are never left. A rejected transition leaves the Run unchanged.
/// </summary>
public sealed class BackupRun
{
    private BackupRun() { } // EF

    public BackupRunId Id { get; private set; }
    public BackupJobId JobId { get; private set; }
    public DeviceId DeviceId { get; private set; }
    public UserId UserId { get; private set; }
    public SpaceId SpaceId { get; private set; }
    public NodeId DeviceRootNodeId { get; private set; }
    public int JobRevision { get; private set; }
    public DeleteMode DeleteModeSnapshot { get; private set; }
    public RunState State { get; private set; }
    public PlanPhase PlanPhase { get; private set; }
    public RunTrigger Trigger { get; private set; }
    public int ProtocolVersion { get; private set; }
    public int? DeclaredBatchCount { get; private set; }
    public int? DeclaredEntryCount { get; private set; }
    public int? DeclaredDeletionCount { get; private set; }
    public Guid? QuotaReservationId { get; private set; }
    public long ReservedBytes { get; private set; }
    public DateTimeOffset? LinkLeaseUntil { get; private set; }
    public DateTimeOffset? UploadsActivatedAt { get; private set; }
    public MassDeletionDecision? MassDeletionDecision { get; private set; }
    public PendingDeletionId? PendingDeletionId { get; private set; }
    public string? SourceActiveFilesAtClose { get; private set; }
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset LastActivityAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public string? EndReason { get; private set; }
    public DateTimeOffset? CleanupCompletedAt { get; private set; }
    public string Stats { get; private set; } = "{}";

    public bool IsTerminal => State is RunState.Completed or RunState.CompletedWithErrors or RunState.Failed or RunState.Cancelled or RunState.Abandoned;
    public bool IsActive => !IsTerminal;

    public static BackupRun Open(BackupRunId id, BackupJob job, RunTrigger trigger, int protocolVersion, DateTimeOffset now) => new()
    {
        Id = id, JobId = job.Id, DeviceId = job.DeviceId, UserId = job.OwnerUserId, SpaceId = job.SpaceId, DeviceRootNodeId = job.DeviceRootNodeId,
        JobRevision = job.Revision, DeleteModeSnapshot = job.DeleteMode, State = RunState.Planning, PlanPhase = PlanPhase.Open, Trigger = trigger,
        ProtocolVersion = protocolVersion, StartedAt = now, LastActivityAt = now,
    };

    /// <summary>Real progress only (batches, close, replan, complete; Q82): the activity never goes backwards.</summary>
    public void TouchActivity(DateTimeOffset now)
    {
        RequireActive();
        if (now > LastActivityAt) LastActivityAt = now;
    }

    public void BeginClosing(DateTimeOffset now)
    {
        RequirePhase(PlanPhase.Open);
        PlanPhase = PlanPhase.Closing;
        TouchActivity(now);
    }

    /// <summary>Open to Closing, keeping the counts the Agent declared (issue 0113): a repeated close compares nothing again.</summary>
    public void BeginClosing(int batchCount, int entryCount, int deletionCount, DateTimeOffset now)
    {
        BeginClosing(now);
        DeclaredBatchCount = batchCount;
        DeclaredEntryCount = entryCount;
        DeclaredDeletionCount = deletionCount;
    }

    /// <summary>Closing to Linking with the reservation of the whole plan (null and 0 bytes when no file needs space).</summary>
    public void BeginLinking(Guid? reservationId, long reservedBytes, DateTimeOffset now)
    {
        BeginLinking(now);
        QuotaReservationId = reservationId;
        ReservedBytes = reservedBytes;
    }

    /// <summary>Records the active Files of each source with deletions, counted before the link phase (Q75). Only while closing.</summary>
    public void SetSourceActiveFilesAtClose(string? json)
    {
        RequirePhase(PlanPhase.Closing);
        SourceActiveFilesAtClose = json;
    }

    /// <summary>The once-per-Run decision on the deletions (N13). A decision already taken is never replaced.</summary>
    public bool SetMassDeletionDecision(MassDeletionDecision decision, PendingDeletionId? pending)
    {
        if (MassDeletionDecision is not (null or DeviceCloud.Backup.Domain.MassDeletionDecision.None)) return false;
        MassDeletionDecision = decision;
        PendingDeletionId = pending;
        return true;
    }

    public void BeginLinking(DateTimeOffset now)
    {
        RequirePhase(PlanPhase.Closing);
        PlanPhase = PlanPhase.Linking;
        TouchActivity(now);
    }

    /// <summary>
    /// Takes the lease of the link phase (issue 0114) for <paramref name="leaseFor"/>: false when another request holds a valid one, so only one close creates Versions.
    /// </summary>
    public bool TryTakeLinkLease(DateTimeOffset now, TimeSpan leaseFor)
    {
        RequirePhase(PlanPhase.Linking);
        if (LinkLeaseUntil is { } until && until > now) return false;
        LinkLeaseUntil = now + leaseFor;
        return true;
    }

    public void ReleaseLinkLease() => LinkLeaseUntil = null;

    /// <summary>Entries the link phase turned into uploads because their Blob was no longer available; kept in <see cref="Stats"/> so a repeated close answers the same count.</summary>
    public int ConvertedToUpload =>
        System.Text.Json.Nodes.JsonNode.Parse(Stats) is System.Text.Json.Nodes.JsonObject o && o["convertedToUpload"] is { } n ? n.GetValue<int>() : 0;

    public void AddConvertedToUpload(int count)
    {
        if (count <= 0) return;
        var o = System.Text.Json.Nodes.JsonNode.Parse(Stats) as System.Text.Json.Nodes.JsonObject ?? new System.Text.Json.Nodes.JsonObject();
        o["convertedToUpload"] = ConvertedToUpload + count;
        Stats = o.ToJsonString();
    }

    /// <summary>A live counter of <see cref="Stats"/> (backup.md section 2.7); 0 when it was never touched.</summary>
    public long Stat(string name) =>
        System.Text.Json.Nodes.JsonNode.Parse(Stats) is System.Text.Json.Nodes.JsonObject o && o[name] is System.Text.Json.Nodes.JsonValue v ? v.GetValue<long>() : 0;

    /// <summary>One counter of a map of <see cref="Stats"/> such as <c>errorsByCode</c>; 0 when absent.</summary>
    public long Stat(string map, string key) =>
        System.Text.Json.Nodes.JsonNode.Parse(Stats) is System.Text.Json.Nodes.JsonObject o && o[map] is System.Text.Json.Nodes.JsonObject m && m[key] is System.Text.Json.Nodes.JsonValue v
            ? v.GetValue<long>() : 0;

    /// <summary>Adds to a live counter. It also works on a terminal Run: a late commit is still counted (backup.md section 6.13).</summary>
    public void AddStat(string name, long by = 1)
    {
        var o = System.Text.Json.Nodes.JsonNode.Parse(Stats) as System.Text.Json.Nodes.JsonObject ?? new System.Text.Json.Nodes.JsonObject();
        o[name] = Stat(name) + by;
        Stats = o.ToJsonString();
    }

    /// <summary>Sets a counter of <see cref="Stats"/> (the computation of the report at the end of the Run, issue 0119).</summary>
    public void SetStat(string name, long value)
    {
        var o = System.Text.Json.Nodes.JsonNode.Parse(Stats) as System.Text.Json.Nodes.JsonObject ?? new System.Text.Json.Nodes.JsonObject();
        o[name] = value;
        Stats = o.ToJsonString();
    }

    /// <summary>Replaces a map of <see cref="Stats"/> such as <c>errorsByCode</c>.</summary>
    public void SetStat(string map, IReadOnlyDictionary<string, long> values)
    {
        var o = System.Text.Json.Nodes.JsonNode.Parse(Stats) as System.Text.Json.Nodes.JsonObject ?? new System.Text.Json.Nodes.JsonObject();
        var m = new System.Text.Json.Nodes.JsonObject();
        foreach (var (key, value) in values.OrderBy(v => v.Key, StringComparer.Ordinal)) m[key] = value;
        o[map] = m;
        Stats = o.ToJsonString();
    }

    public void AddStat(string map, string key, long by = 1)
    {
        var o = System.Text.Json.Nodes.JsonNode.Parse(Stats) as System.Text.Json.Nodes.JsonObject ?? new System.Text.Json.Nodes.JsonObject();
        var m = o[map] as System.Text.Json.Nodes.JsonObject ?? new System.Text.Json.Nodes.JsonObject();
        m[key] = Stat(map, key) + by;
        o[map] = m;
        Stats = o.ToJsonString();
    }

    public void ActivateUploads(DateTimeOffset now)
    {
        RequirePhase(PlanPhase.Linking);
        State = RunState.Uploading;
        PlanPhase = PlanPhase.Done;
        UploadsActivatedAt = now;
        LinkLeaseUntil = null;
        TouchActivity(now);
    }

    public void Complete(bool hasErrors, DateTimeOffset now)
    {
        RequireActive();
        if (State != RunState.Uploading) throw new BackupDomainException(BackupErrorCodes.PlanNotFinished, "the plan of the Run is not finished");
        Finish(hasErrors ? RunState.CompletedWithErrors : RunState.Completed, null, now);
    }

    /// <summary>Marks the post-commit cleanup of a terminal Run as done; idempotent (the first mark stays).</summary>
    public void MarkCleanupCompleted(DateTimeOffset now)
    {
        if (!IsTerminal) throw new BackupDomainException(BackupErrorCodes.InvalidRunTransition, "only a terminal Run has a cleanup to complete");
        CleanupCompletedAt ??= now;
    }

    public void Fail(string endReason, DateTimeOffset now) => End(RunState.Failed, endReason, now);

    public void Cancel(string endReason, DateTimeOffset now) => End(RunState.Cancelled, endReason, now);

    public void Abandon(string endReason, DateTimeOffset now) => End(RunState.Abandoned, endReason, now);

    private void End(RunState target, string reason, DateTimeOffset now)
    {
        RequireActive();
        if (!IsKnown(reason) || EndReasons.StateOf(reason) != target)
            throw new BackupDomainException(BackupErrorCodes.InvalidRunTransition, $"'{reason}' does not end a Run in {target}");
        // The plan is only closed against the quota or the Space while it is closing (backup.md section 2.3).
        if (reason is EndReasons.QuotaExceeded or EndReasons.SpaceDeleting && !(State == RunState.Planning && PlanPhase == PlanPhase.Closing))
            throw new BackupDomainException(BackupErrorCodes.InvalidRunTransition, $"'{reason}' only applies while the plan is closing");
        Finish(target, reason, now);
    }

    private static bool IsKnown(string reason)
    {
        try { _ = EndReasons.StateOf(reason); return true; }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    private void Finish(RunState target, string? reason, DateTimeOffset now)
    {
        State = target;
        EndReason = reason;
        FinishedAt = now;
    }

    private void RequirePhase(PlanPhase expected)
    {
        RequireActive();
        if (State != RunState.Planning || PlanPhase != expected)
            throw new BackupDomainException(BackupErrorCodes.InvalidRunTransition, $"the Run is in {State}/{PlanPhase}, expected Planning/{expected}");
    }

    private void RequireActive()
    {
        if (IsTerminal) throw new BackupDomainException(BackupErrorCodes.RunNotActive, "the Run already ended");
    }
}
