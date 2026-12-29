using System.Text.Json;

namespace DeviceCloud.Approvals.Domain;

/// <summary>What is needed to ask for an approval. <see cref="AiText"/> is free text written by the AI, apart from the summary.</summary>
public sealed record NewApprovalRequest(
    Guid OwnerUserId,
    RequesterKind RequesterKind,
    Guid RequesterCredentialId,
    string RequesterLabel,
    string Operation,
    JsonElement Parameters,
    JsonElement Targets,
    IReadOnlyList<Guid> TargetNodeIds,
    string Summary)
{
    public Guid? RequesterSessionId { get; init; }
    public string? ClientId { get; init; }
    public JsonElement? AiText { get; init; }
    public string? McpCallId { get; init; }
    public bool DeliveredAsTask { get; init; }
}

/// <summary>A request of an AI credential that its owner approves or rejects (approvals.md section 2).</summary>
public sealed class ApprovalRequest
{
    private ApprovalRequest()
    {
    }

    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public RequesterKind RequesterKind { get; private set; }
    public Guid RequesterCredentialId { get; private set; }
    public Guid? RequesterSessionId { get; private set; }
    public string? ClientId { get; private set; }
    public string RequesterLabel { get; private set; } = "";
    public string Operation { get; private set; } = "";
    public string ParamsJson { get; private set; } = "";
    public string ParamsHash { get; private set; } = "";
    public string TargetsJson { get; private set; } = "";
    public Guid[] TargetNodeIds { get; private set; } = [];
    public string Summary { get; private set; } = "";
    public string? AiTextJson { get; private set; }
    public ApprovalStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }
    public Guid? DecidedByUserId { get; private set; }
    public Guid? DecidedSessionId { get; private set; }
    public DateTimeOffset? ExecutingSince { get; private set; }
    public Guid? ExecutingInstanceId { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public string? ResultJson { get; private set; }
    public string? FailureCode { get; private set; }
    public string? McpCallId { get; private set; }
    public int Version { get; private set; }
    public bool DecidedBySuperadmin { get; private set; }
    public DateTimeOffset? OwnerAcknowledgedAt { get; private set; }
    public bool Reauthenticated { get; private set; }
    public bool DeliveredAsTask { get; private set; }

    public TargetFingerprint Targets => TargetFingerprint.Parse(TargetsJson);

    public static ApprovalRequest Create(NewApprovalRequest draft, TimeSpan lifetime, DateTimeOffset now) => new();

    public bool IsExpired(DateTimeOffset now) => false;

    public ApprovalTransition Approve(Guid userId, Guid sessionId, Guid instanceId, bool reauthenticated, DateTimeOffset now) => Stub(now);

    public ApprovalTransition Reject(Guid userId, Guid sessionId, DateTimeOffset now) => Stub(now);

    public ApprovalTransition Cancel(string? reason, DateTimeOffset now) => Stub(now);

    public ApprovalTransition Expire(DateTimeOffset now) => Stub(now);

    public ApprovalTransition Succeed(Guid instanceId, string? resultJson, DateTimeOffset now) => Stub(now);

    public ApprovalTransition Fail(Guid instanceId, string code, string? resultJson, DateTimeOffset now) => Stub(now);

    public ApprovalTransition Interrupt(DateTimeOffset now) => Stub(now);

    private ApprovalTransition Stub(DateTimeOffset now) => new(Status, Status, now);
}
