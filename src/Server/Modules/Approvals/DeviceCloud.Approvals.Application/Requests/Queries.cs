using System.Text.Json;
using System.Text.Json.Serialization;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Approvals.Application.Requests;

public sealed record ApprovalOwner(string UserName, string DisplayName);

public sealed record ApprovalRequester(
    string Kind,
    string Label,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ClientId);

public sealed record ApprovalListItem(
    Guid Id,
    string Operation,
    string Status,
    string Summary,
    ApprovalRequester Requester,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    bool RejectedBySuperadmin,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ApprovalOwner? Owner);

public sealed record ApprovalList(IReadOnlyList<ApprovalListItem> Items, string? NextCursor);

public sealed record ApprovalDecider(string UserName, string DisplayName, bool IsSuperadmin);

public sealed record SimilarInterrupted(Guid Id, DateTimeOffset At);

/// <summary>What the approver sees of one request (approvals.md section 10). The text of the AI is apart from the summary.</summary>
public sealed record ApprovalDetail(
    Guid Id,
    string Operation,
    string Status,
    string Summary,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? AiText,
    ApprovalRequester Requester,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? DecidedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ApprovalDecider? DecidedBy,
    bool RejectedBySuperadmin,
    JsonElement View,
    string ViewHash,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SimilarInterrupted? SimilarInterrupted,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Result,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FailureCode,
    string ParamsHash,
    int Version,
    bool CanDecide,
    bool CanReject,
    bool RequiresReauthentication,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ApprovalOwner? Owner);

public sealed record ApprovalQueryResult<T>(T? Value, string? Code = null)
    where T : class;

/// <summary>The inbox: the own requests, or everybody's for the superadmin (approvals.md section 5).</summary>
#pragma warning disable CS9113 // skeleton
public sealed class ListApprovals(
    IApprovalRepository repository,
    IIdentityQueries identity,
    IAuditLog audit,
    IApprovalCursorProtector cursors,
    TimeProvider time)
{
    public const int PageSize = 50;

    public Task<ApprovalQueryResult<ApprovalList>> ExecuteAsync(CurrentPrincipal principal, string? status, string? scope, string? cursor,
        string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(new ApprovalQueryResult<ApprovalList>(new ApprovalList([], null)));
}

public sealed class GetApprovalSummaryCount(IApprovalRepository repository, TimeProvider time)
{
    public Task<ApprovalQueryResult<ApprovalCounts>> ExecuteAsync(CurrentPrincipal principal, CancellationToken ct) =>
        Task.FromResult(new ApprovalQueryResult<ApprovalCounts>(new ApprovalCounts(0, 0)));
}

public sealed class GetApproval(
    ApprovalOperations operations,
    IApprovalRepository repository,
    IIdentityQueries identity,
    IAuditLog audit,
    TimeProvider time)
{
    public Task<ApprovalQueryResult<ApprovalDetail>> ExecuteAsync(CurrentPrincipal principal, Guid id, string? sourceAddress,
        CancellationToken ct) =>
        Task.FromResult(new ApprovalQueryResult<ApprovalDetail>(null, "approval_not_found"));
}
