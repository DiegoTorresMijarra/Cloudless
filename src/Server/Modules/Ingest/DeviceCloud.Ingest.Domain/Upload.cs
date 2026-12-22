namespace DeviceCloud.Ingest.Domain;

/// <summary>What Backup authorizes and Ingest stores (ingest.md 2.1).</summary>
public sealed record NewUpload(
    UploadId Id, DeviceId DeviceId, UserId UserId, CorrelationId CorrelationId, string GrantKey, NodeId BaseNodeId,
    string RelativeDirectory, string FileName, string NodePath, string Sha256, long Size, DateTimeOffset SourceMTime,
    QuotaReservationId? QuotaReservationId, long ReservedShareBytes, bool Ready, DateTimeOffset Now);

/// <summary>A registration made by a user from the PWA (ingest.md 12.2): born <c>Ready</c>, without Device or quota reservation.</summary>
public sealed record NewInteractiveUpload(
    UploadId Id, UserId UserId, CorrelationId BatchId, string ClientKey, NodeId ParentNodeId, InteractiveItem Item, DateTimeOffset Now);

/// <summary>One file being transferred to the server (ingest.md 2.2). Every transition returns an outcome and a rejected one changes nothing.</summary>
public sealed class Upload
{
    private Upload() { } // EF

    public UploadId Id { get; private set; }
    public UploadKind Kind { get; private set; }
    public DeviceId? DeviceId { get; private set; }
    public UserId UserId { get; private set; }
    public CorrelationId CorrelationId { get; private set; }
    public string GrantKey { get; private set; } = "";
    public NodeId BaseNodeId { get; private set; }
    public string RelativeDirectory { get; private set; } = "";
    public string FileName { get; private set; } = "";
    public string NodePath { get; private set; } = "";
    /// <summary>The expected hash: always set for Backup, optional for interactive uploads.</summary>
    public string? Sha256 { get; private set; }
    public string? ComputedSha256 { get; private set; }
    public InteractiveNamePolicy? NamePolicy { get; private set; }
    public string? FinalName { get; private set; }
    public bool? IsCurrent { get; private set; }
    public long Size { get; private set; }
    public DateTimeOffset SourceMTime { get; private set; }
    public QuotaReservationId? QuotaReservationId { get; private set; }
    public long ReservedShareBytes { get; private set; }
    public UploadState State { get; private set; }
    public TusResourceId? TusResourceId { get; private set; }
    public long Offset { get; private set; }
    public StagingKey? StagingKey { get; private set; }
    public DateTimeOffset? ResourceCreatedAt { get; private set; }
    public DateTimeOffset LastActivityAt { get; private set; }
    public DateTimeOffset? FinalizeLeaseUntil { get; private set; }
    public FinalizeToken? FinalizeToken { get; private set; }
    public bool CancelRequested { get; private set; }
    public string? CancelReason { get; private set; }
    public UploadResult? Result { get; private set; }
    public Guid? VersionId { get; private set; }
    public NodeId? NodeId { get; private set; }
    public string? FailureCode { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }

    public bool IsTerminal => State is UploadState.Committed or UploadState.HashMismatch or UploadState.Failed or UploadState.Cancelled;

    public static Upload Register(NewUpload n)
    {
        if (n.Size < 0) throw new ArgumentOutOfRangeException(nameof(n), "Size must not be negative.");
        if (n.Ready && n.QuotaReservationId is null && n.Size > 0) throw new ArgumentException("A ready upload with bytes needs its reservation.", nameof(n));
        return new Upload
        {
            Id = n.Id, DeviceId = n.DeviceId, UserId = n.UserId, CorrelationId = n.CorrelationId, GrantKey = n.GrantKey,
            BaseNodeId = n.BaseNodeId, RelativeDirectory = n.RelativeDirectory, FileName = n.FileName, NodePath = n.NodePath,
            Sha256 = n.Sha256, Size = n.Size, SourceMTime = n.SourceMTime, QuotaReservationId = n.QuotaReservationId,
            ReservedShareBytes = n.ReservedShareBytes, State = n.Ready ? UploadState.Ready : UploadState.Waiting,
            LastActivityAt = n.Now, CreatedAt = n.Now,
        };
    }

    public static Upload RegisterInteractive(NewInteractiveUpload n) => new()
    {
        Id = n.Id, Kind = UploadKind.Interactive, UserId = n.UserId, CorrelationId = n.BatchId, GrantKey = n.ClientKey,
        BaseNodeId = n.ParentNodeId, RelativeDirectory = n.Item.RelativeDirectory, FileName = n.Item.FileName,
        NodePath = n.Item.RelativePath, Sha256 = n.Item.Sha256, NamePolicy = n.Item.NamePolicy, Size = n.Item.Size,
        SourceMTime = n.Item.MTime, State = UploadState.Ready, LastActivityAt = n.Now, CreatedAt = n.Now,
    };

    public OwnerCheck CheckOwner(DeviceId device) => device == DeviceId ? OwnerCheck.Owned : OwnerCheck.NotFound;

    /// <summary>ingest.md 12.4: only an interactive upload of that user; a backup upload is never the user's from a Pwa Session.</summary>
    public OwnerCheck CheckInteractiveOwner(UserId user) => Kind == UploadKind.Interactive && user == UserId ? OwnerCheck.Owned : OwnerCheck.NotFound;

    /// <summary>ingest.md 12.4: the interactive metadata is optional; what the client sends is compared with the grant, <c>mtime</c> at millisecond precision.</summary>
    public MetadataCheck CheckInteractiveMetadata(string? sha256, long? size, DateTimeOffset? mtime, long uploadLength)
    {
        if (sha256 is not null && Sha256 is not null && !string.Equals(sha256, Sha256, StringComparison.OrdinalIgnoreCase)) return new(MetadataFields.Sha256);
        if (size is not null && size != Size) return new(MetadataFields.Size);
        if (mtime is not null && mtime.Value.ToUnixTimeMilliseconds() != SourceMTime.ToUnixTimeMilliseconds()) return new(MetadataFields.MTime);
        if (uploadLength != Size) return new(MetadataFields.UploadLength);
        return new(null);
    }

    /// <summary>Keeps the hash the server recalculated (ingest.md 12.5): it is the hash of the Blob.</summary>
    public Transition RecordComputedHash(FinalizeToken token, string sha256)
    {
        if (!Holds(token)) return Transition.Rejected;
        ComputedSha256 = sha256;
        return Transition.Applied;
    }

    /// <summary>Compares in the order of ingest.md 6.2. <c>NodePath</c> is compared ordinally and exactly; <c>mtime</c> at millisecond precision.</summary>
    public MetadataCheck CheckMetadata(TusMetadata m)
    {
        if (m.RunId != CorrelationId.Value) return new(MetadataFields.RunId);
        if (!string.Equals(m.NodePath, NodePath, StringComparison.Ordinal)) return new(MetadataFields.NodePath);
        if (!string.Equals(m.Sha256, Sha256, StringComparison.Ordinal)) return new(MetadataFields.Sha256);
        if (m.Size != Size) return new(MetadataFields.Size);
        if (m.MTime.ToUnixTimeMilliseconds() != SourceMTime.ToUnixTimeMilliseconds()) return new(MetadataFields.MTime);
        if (m.UploadLength != Size) return new(MetadataFields.UploadLength);
        return new(null);
    }

    public Transition Activate(QuotaReservationId? reservation, DateTimeOffset now)
    {
        if (State != UploadState.Waiting) return Transition.Rejected;
        if (reservation is null && Size > 0) throw new ArgumentException("An upload with bytes needs a reservation to be activated.", nameof(reservation));
        QuotaReservationId = reservation;
        State = UploadState.Ready;
        LastActivityAt = now;
        return Transition.Applied;
    }

    public CreateResourceOutcome BeginReceiving(TusResourceId resource, StagingKey staging, DateTimeOffset now)
    {
        switch (State)
        {
            case UploadState.Waiting: return CreateResourceOutcome.NotReady;
            case UploadState.Ready: break;
            case UploadState.Receiving or UploadState.Received or UploadState.Finalizing or UploadState.PendingRetry:
                return CreateResourceOutcome.InProgress;
            default: return CreateResourceOutcome.Gone;
        }
        TusResourceId = resource; StagingKey = staging; ResourceCreatedAt = now; LastActivityAt = now; Offset = 0;
        State = UploadState.Receiving;
        return CreateResourceOutcome.Created;
    }

    /// <summary>Termination or inactivity expiry: the resource and staging are dropped (the caller deletes the file) and the upload can start over.</summary>
    public Transition ReturnToReady(DateTimeOffset now)
    {
        if (State != UploadState.Receiving) return Transition.Rejected;
        TusResourceId = null; StagingKey = null; ResourceCreatedAt = null; Offset = 0; LastActivityAt = now;
        State = UploadState.Ready;
        return Transition.Applied;
    }

    public Transition RecordProgress(long offset, DateTimeOffset now)
    {
        if (State != UploadState.Receiving || offset < 0 || offset > Size) return Transition.Rejected;
        Offset = offset; LastActivityAt = now;
        if (offset == Size) State = UploadState.Received;
        return Transition.Applied;
    }

    public Transition ClaimFinalization(FinalizeToken token, DateTimeOffset now, TimeSpan lease)
    {
        if (State is not (UploadState.Received or UploadState.PendingRetry)) return Transition.Rejected;
        FinalizeToken = token; FinalizeLeaseUntil = now + lease; LastActivityAt = now;
        State = UploadState.Finalizing;
        return Transition.Applied;
    }

    public Transition RenewLease(FinalizeToken token, DateTimeOffset now, TimeSpan lease)
    {
        if (!Holds(token)) return Transition.Rejected;
        FinalizeLeaseUntil = now + lease;
        return Transition.Applied;
    }

    /// <summary>The lease expired: a worker died. Without staging the upload can no longer finish and fails with <c>finalize_timeout</c>.</summary>
    public Transition RecoverExpiredLease(DateTimeOffset now, bool stagingExists)
    {
        if (State != UploadState.Finalizing || FinalizeLeaseUntil is null || FinalizeLeaseUntil > now) return Transition.Rejected;
        FinalizeToken = null; FinalizeLeaseUntil = null;
        if (stagingExists)
        {
            State = UploadState.Received; LastActivityAt = now;
            return Transition.Applied;
        }
        Finish(UploadState.Failed, UploadFailureCodes.FinalizeTimeout, now);
        return Transition.Applied;
    }

    /// <summary>Step 4 of ingest.md 6.4: with the token, a requested cancellation wins and the upload becomes Cancelled.</summary>
    public PreCommitCheck CheckBeforeCommit(FinalizeToken token, DateTimeOffset now)
    {
        if (!Holds(token)) return PreCommitCheck.LeaseLost;
        if (!CancelRequested) return PreCommitCheck.Proceed;
        Finish(UploadState.Cancelled, null, now);
        return PreCommitCheck.Cancelled;
    }

    /// <summary>I3: a cancellation requested after the check of step 4 does not undo the Version already being created.</summary>
    public Transition Commit(FinalizeToken token, UploadResult result, Guid? versionId, NodeId node, DateTimeOffset now, bool preCommitCheckPassed,
        string? finalName = null, bool? isCurrent = null)
    {
        if (!Holds(token) || (CancelRequested && !preCommitCheckPassed)) return Transition.Rejected;
        Result = result; VersionId = versionId; NodeId = node; FinalName = finalName; IsCurrent = isCurrent;
        Finish(UploadState.Committed, null, now);
        return Transition.Applied;
    }

    public Transition MarkHashMismatch(FinalizeToken token, DateTimeOffset now)
    {
        if (!Holds(token)) return Transition.Rejected;
        Finish(UploadState.HashMismatch, UploadFailureCodes.HashMismatch, now);
        return Transition.Applied;
    }

    public Transition Fail(FinalizeToken token, string code, DateTimeOffset now)
    {
        if (!Holds(token)) return Transition.Rejected;
        Finish(UploadState.Failed, code, now);
        return Transition.Applied;
    }

    public Transition MarkPendingRetry(FinalizeToken token, string code, DateTimeOffset now)
    {
        if (!Holds(token)) return Transition.Rejected;
        FailureCode = code; FinalizeToken = null; FinalizeLeaseUntil = null; LastActivityAt = now;
        State = UploadState.PendingRetry;
        return Transition.Applied;
    }

    public CancelOutcome Cancel(string reason, DateTimeOffset now)
    {
        if (IsTerminal) return CancelOutcome.NoChange;
        CancelReason = reason;
        if (State == UploadState.Finalizing)
        {
            CancelRequested = true;
            return CancelOutcome.CancelRequested;
        }
        Finish(UploadState.Cancelled, null, now);
        return CancelOutcome.Cancelled;
    }

    /// <summary>Issue 0124: no activity for <paramref name="expiry"/>. Receiving goes back to Ready (the caller deletes the staging); Received and PendingRetry fail with finalize_timeout.</summary>
    public InactivityOutcome ExpireInactivity(DateTimeOffset now, TimeSpan expiry)
    {
        if (LastActivityAt >= now - expiry) return InactivityOutcome.None;
        switch (State)
        {
            case UploadState.Receiving:
                return ReturnToReady(now) == Transition.Applied ? InactivityOutcome.ReturnedToReady : InactivityOutcome.None;
            case UploadState.Received or UploadState.PendingRetry:
                Finish(UploadState.Failed, UploadFailureCodes.FinalizeTimeout, now);
                return InactivityOutcome.Failed;
            default:
                return InactivityOutcome.None;
        }
    }

    /// <summary>Issue 0124 (N8): a Waiting or Ready upload registered more than <paramref name="maxAge"/> ago is Cancelled with grant_expired.</summary>
    public Transition ExpireGrant(DateTimeOffset now, TimeSpan maxAge)
    {
        if (State is not (UploadState.Waiting or UploadState.Ready) || CreatedAt >= now - maxAge) return Transition.Rejected;
        return Cancel(CancelReasons.GrantExpired, now) == CancelOutcome.Cancelled ? Transition.Applied : Transition.Rejected;
    }

    private bool Holds(FinalizeToken token) => State == UploadState.Finalizing && FinalizeToken is { } t && t == token;

    private void Finish(UploadState state, string? failureCode, DateTimeOffset now)
    {
        State = state; FailureCode = failureCode; FinishedAt = now; LastActivityAt = now;
        FinalizeToken = null; FinalizeLeaseUntil = null;
    }
}
