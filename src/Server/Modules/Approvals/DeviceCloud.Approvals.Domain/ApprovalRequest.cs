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

    public static ApprovalRequest Create(NewApprovalRequest draft, TimeSpan lifetime, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(lifetime, TimeSpan.Zero);
        var parameters = CanonicalJson.Canonicalize(draft.Parameters);
        return new ApprovalRequest
        {
            Id = Guid.CreateVersion7(now),
            OwnerUserId = draft.OwnerUserId,
            RequesterKind = draft.RequesterKind,
            RequesterCredentialId = draft.RequesterCredentialId,
            RequesterSessionId = draft.RequesterSessionId,
            ClientId = draft.ClientId,
            RequesterLabel = draft.RequesterLabel,
            Operation = draft.Operation,
            ParamsJson = parameters,
            ParamsHash = CanonicalJson.Hash(parameters),
            TargetsJson = TargetFingerprint.From(draft.Targets).Json,
            TargetNodeIds = [.. draft.TargetNodeIds],
            Summary = draft.Summary,
            AiTextJson = draft.AiText is { } aiText ? CanonicalJson.Canonicalize(aiText) : null,
            Status = ApprovalStatus.Pending,
            CreatedAt = now,
            ExpiresAt = now + lifetime,
            McpCallId = draft.McpCallId,
            DeliveredAsTask = draft.DeliveredAsTask,
            Version = 1,
        };
    }

    public bool IsExpired(DateTimeOffset now) => now >= ExpiresAt;

    public ApprovalTransition Approve(Guid userId, Guid sessionId, Guid instanceId, bool reauthenticated, DateTimeOffset now)
    {
        EnsureDecidable(now);
        return Apply(new(Status, ApprovalStatus.Executing, now)
        {
            DecidedAt = now,
            DecidedByUserId = userId,
            DecidedSessionId = sessionId,
            ExecutingSince = now,
            ExecutingInstanceId = instanceId,
            Reauthenticated = reauthenticated,
        });
    }

    public ApprovalTransition Reject(Guid userId, Guid sessionId, DateTimeOffset now)
    {
        EnsureDecidable(now);
        return Apply(new(Status, ApprovalStatus.Rejected, now)
        {
            DecidedAt = now,
            DecidedByUserId = userId,
            DecidedSessionId = sessionId,
            DecidedBySuperadmin = userId != OwnerUserId,
            FinishedAt = now,
        });
    }

    /// <summary>The reason is kept in <see cref="FailureCode"/>; a cancellation by the credential itself has none.</summary>
    public ApprovalTransition Cancel(string? reason, DateTimeOffset now)
    {
        EnsureDecidable(now);
        return Apply(new(Status, ApprovalStatus.Cancelled, now) { FailureCode = reason, FinishedAt = now });
    }

    public ApprovalTransition Expire(DateTimeOffset now)
    {
        if (Status != ApprovalStatus.Pending) throw new ApprovalNotPendingException();
        if (!IsExpired(now)) throw new InvalidOperationException("The request has not expired yet.");
        return Apply(ExpiryAt(now));
    }

    public ApprovalTransition Succeed(Guid instanceId, JsonElement? result, DateTimeOffset now)
    {
        EnsureRunBy(instanceId);
        var resultJson = CanonicalResult(result);
        return Apply(new(Status, ApprovalStatus.Succeeded, now) { ExecutingInstanceId = instanceId, ResultJson = resultJson, FinishedAt = now });
    }

    public ApprovalTransition Fail(Guid instanceId, string code, JsonElement? result, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        EnsureRunBy(instanceId);
        var resultJson = CanonicalResult(result);
        return Apply(new(Status, ApprovalStatus.Failed, now)
        {
            ExecutingInstanceId = instanceId,
            FailureCode = code,
            ResultJson = resultJson,
            FinishedAt = now,
        });
    }

    /// <summary>The result is unknown. <see cref="FinishedAt"/> is set so that retention applies; a late result replaces it.</summary>
    public ApprovalTransition Interrupt(DateTimeOffset now)
    {
        if (Status != ApprovalStatus.Executing) throw Forbidden();
        return Apply(new(Status, ApprovalStatus.Interrupted, now) { FinishedAt = now });
    }

    private static string? CanonicalResult(JsonElement? result) =>
        result is { } value ? CanonicalJson.Canonicalize(value) : null;

    private ApprovalTransition ExpiryAt(DateTimeOffset now) => new(Status, ApprovalStatus.Expired, now) { FinishedAt = now };

    private void EnsureDecidable(DateTimeOffset now)
    {
        if (Status == ApprovalStatus.Expired) throw new ApprovalExpiredException();
        if (Status != ApprovalStatus.Pending) throw new ApprovalNotPendingException();
        if (IsExpired(now)) throw new ApprovalExpiredException(Apply(ExpiryAt(now)));
    }

    private void EnsureRunBy(Guid instanceId)
    {
        if (Status is not (ApprovalStatus.Executing or ApprovalStatus.Interrupted) || ExecutingInstanceId != instanceId)
            throw Forbidden();
    }

    private InvalidOperationException Forbidden() => new($"The request is {Status} and does not allow this change.");

    private ApprovalTransition Apply(ApprovalTransition transition)
    {
        Status = transition.To;
        DecidedAt = transition.DecidedAt ?? DecidedAt;
        DecidedByUserId = transition.DecidedByUserId ?? DecidedByUserId;
        DecidedSessionId = transition.DecidedSessionId ?? DecidedSessionId;
        ExecutingSince = transition.ExecutingSince ?? ExecutingSince;
        ExecutingInstanceId = transition.ExecutingInstanceId ?? ExecutingInstanceId;
        FinishedAt = transition.FinishedAt ?? FinishedAt;
        ResultJson = transition.ResultJson ?? ResultJson;
        FailureCode = transition.FailureCode ?? FailureCode;
        DecidedBySuperadmin |= transition.DecidedBySuperadmin;
        Reauthenticated |= transition.Reauthenticated;
        Version++;
        return transition;
    }
}
