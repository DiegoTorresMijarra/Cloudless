namespace DeviceCloud.Ingest.Domain;

/// <summary>What Backup authorizes and Ingest stores (ingest.md 2.1).</summary>
public sealed record NewUpload(
    UploadId Id, DeviceId DeviceId, UserId UserId, CorrelationId CorrelationId, string GrantKey, NodeId BaseNodeId,
    string RelativeDirectory, string FileName, string NodePath, string Sha256, long Size, DateTimeOffset SourceMTime,
    QuotaReservationId? QuotaReservationId, long ReservedShareBytes, bool Ready, DateTimeOffset Now);

/// <summary>One file being transferred to the server (ingest.md 2.2). Every transition returns an outcome and a rejected one changes nothing.</summary>
public sealed class Upload
{
    private Upload() { } // EF

    public UploadId Id { get; private set; }
    public DeviceId DeviceId { get; private set; }
    public UserId UserId { get; private set; }
    public CorrelationId CorrelationId { get; private set; }
    public string GrantKey { get; private set; } = "";
    public NodeId BaseNodeId { get; private set; }
    public string RelativeDirectory { get; private set; } = "";
    public string FileName { get; private set; } = "";
    public string NodePath { get; private set; } = "";
    public string Sha256 { get; private set; } = "";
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

    public static Upload Register(NewUpload n) => new();

    public OwnerCheck CheckOwner(DeviceId device) => default;

    public MetadataCheck CheckMetadata(TusMetadata metadata) => default;

    public Transition Activate(QuotaReservationId reservation, DateTimeOffset now) => default;

    public CreateResourceOutcome BeginReceiving(TusResourceId resource, StagingKey staging, DateTimeOffset now) => default;

    public Transition ReturnToReady(DateTimeOffset now) => default;

    public Transition RecordProgress(long offset, DateTimeOffset now) => default;

    public Transition ClaimFinalization(FinalizeToken token, DateTimeOffset now, TimeSpan lease) => default;

    public Transition RenewLease(FinalizeToken token, DateTimeOffset now, TimeSpan lease) => default;

    public Transition RecoverExpiredLease(DateTimeOffset now, bool stagingExists) => default;

    public PreCommitCheck CheckBeforeCommit(FinalizeToken token, DateTimeOffset now) => default;

    public Transition Commit(FinalizeToken token, UploadResult result, Guid? versionId, NodeId node, DateTimeOffset now, bool preCommitCheckPassed) => default;

    public Transition MarkHashMismatch(FinalizeToken token, DateTimeOffset now) => default;

    public Transition Fail(FinalizeToken token, string code, DateTimeOffset now) => default;

    public Transition MarkPendingRetry(FinalizeToken token, string code, DateTimeOffset now) => default;

    public CancelOutcome Cancel(string reason, DateTimeOffset now) => default;
}
