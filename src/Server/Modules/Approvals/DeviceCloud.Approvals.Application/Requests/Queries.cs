using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Settings;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Domain;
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

/// <summary>Who may read and how a request is shown; shared by the three queries.</summary>
internal static class Reading
{
    private const string FailureCodeField = "failureCode";
    private const string WithheldField = "withheldFromRequester";

    /// <summary>A stored result also says which of its fields its requester does not get; the owner reads them all.</summary>
    public static JsonElement Marked(JsonElement result, IReadOnlyList<string> withheld)
    {
        if (withheld.Count == 0 || result.ValueKind != JsonValueKind.Object) return result;

        var fields = result.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
        fields[WithheldField] = JsonSerializer.SerializeToElement(withheld);
        return JsonSerializer.SerializeToElement(fields);
    }

    /// <summary>What the requester reads of a stored result: without the fields it marks as withheld.</summary>
    public static (JsonElement? Result, string? FailureCode) StoredForRequester(string? json)
    {
        var (_, result, code) = Stored(json);
        if (result is not { } given || !JsonSerializer.Deserialize<JsonElement>(json!).TryGetProperty(WithheldField, out var withheld))
            return (result, code);
        return (ApprovalExecution.Without(given, [.. withheld.EnumerateArray().Select(x => x.GetString()!)]), code);
    }

    /// <summary>The details of a failure plus its code, which is how the requester reads it.</summary>
    public static JsonElement WithFailureCode(JsonElement? details, string code)
    {
        var fields = details is { ValueKind: JsonValueKind.Object } given
            ? given.EnumerateObject().ToDictionary(p => p.Name, p => p.Value)
            : [];
        fields[FailureCodeField] = JsonSerializer.SerializeToElement(code);
        return JsonSerializer.SerializeToElement(fields);
    }

    /// <summary>A stored result: as it is, without its failure code (null if nothing else is left) and the code.</summary>
    public static (JsonElement? Whole, JsonElement? Result, string? FailureCode) Stored(string? json)
    {
        if (json is null) return (null, null, null);

        var whole = JsonSerializer.Deserialize<JsonElement>(json);
        if (whole.ValueKind == JsonValueKind.Object)
            whole = ApprovalExecution.Without(whole, [WithheldField]);
        if (whole.ValueKind != JsonValueKind.Object || !whole.TryGetProperty(FailureCodeField, out var code))
            return (whole, whole, null);

        var rest = whole.EnumerateObject().Where(p => p.Name != FailureCodeField).ToDictionary(p => p.Name, p => p.Value);
        return (whole, rest.Count == 0 ? null : JsonSerializer.SerializeToElement(rest), code.GetString());
    }

    private static readonly Dictionary<string, ApprovalStatus> Statuses =
        Enum.GetValues<ApprovalStatus>().ToDictionary(Name, StringComparer.Ordinal);

    public static bool IsWebUser(CurrentPrincipal principal) =>
        principal is { Type: PrincipalType.User, SessionKind: SessionKind.Pwa, SessionId: not null };

    public static string Name(ApprovalStatus status) => status.ToString().ToLowerInvariant();

    public static bool TryStatus(string name, out ApprovalStatus status) => Statuses.TryGetValue(name, out status);

    /// <summary>A due request reads as expired although nobody has stored it yet.</summary>
    public static ApprovalStatus StatusAt(ApprovalRequest request, DateTimeOffset now) =>
        request.Status == ApprovalStatus.Pending && request.IsExpired(now) ? ApprovalStatus.Expired : request.Status;

    public static ApprovalRequester Requester(ApprovalRequest request) =>
        new(request.RequesterKind == RequesterKind.Token ? "token" : "clientGrant", DisplayText.Clean(request.RequesterLabel), request.ClientId);

    public static async Task<ApprovalOwner> OwnerAsync(IIdentityQueries identity, Guid userId, CancellationToken ct) =>
        await identity.GetUserSummaryAsync(userId, ct) is { } user
            ? new ApprovalOwner(user.UserName, user.DisplayName)
            : new ApprovalOwner("", "");

    public static AuditRecord Audit(TimeProvider time, CurrentPrincipal principal, string action, AuditOutcome outcome,
        ApprovalRequest? request, Dictionary<string, string> details, string? sourceAddress) =>
        new(time.GetUtcNow(), AuditPrincipal.User(principal.UserId), action, outcome,
            request?.TargetNodeIds is [var node, ..] ? node : null, request?.Id, details, sourceAddress);
}

/// <summary>The inbox: the own requests, or everybody's for the superadmin (approvals.md section 5).</summary>
public sealed class ListApprovals(
    IApprovalRepository repository,
    IIdentityQueries identity,
    IAuditLog audit,
    IApprovalCursorProtector cursors,
    TimeProvider time)
{
    public const int PageSize = 50;

    public async Task<ApprovalQueryResult<ApprovalList>> ExecuteAsync(CurrentPrincipal principal, string? status, string? scope,
        string? cursor, string? sourceAddress, CancellationToken ct)
    {
        if (!Reading.IsWebUser(principal)) return Failed(ApprovalErrorCodes.InteractiveSessionRequired);
        var filter = default(ApprovalStatus);
        if (status is not null && !Reading.TryStatus(status, out filter)) return Failed(ApprovalErrorCodes.InvalidQuery);
        if (scope is not (null or "mine" or "all")) return Failed(ApprovalErrorCodes.InvalidQuery);
        var all = scope == "all";
        if (all && principal.Role != GlobalRole.Superadmin) return Failed(ApprovalErrorCodes.SuperadminRequired);

        var query = $"{(all ? "all" : "mine")}|{status}";
        ApprovalCursor? after = null;
        if (cursor is not null
            && !(cursors.Unprotect(principal.UserId, query, cursor) is { } position && ApprovalCursor.TryDecode(position, out after)))
            return Failed(ApprovalErrorCodes.InvalidCursor);

        var now = time.GetUtcNow();
        var page = await repository.ListAsync(
            new ApprovalQuery(all ? null : principal.UserId, status is null ? null : filter, after, PageSize) { AsOf = now }, ct);

        var owners = new Dictionary<Guid, ApprovalOwner>();
        var items = new List<ApprovalListItem>(page.Items.Count);
        foreach (var request in page.Items)
        {
            ApprovalOwner? owner = null;
            if (all && !owners.TryGetValue(request.OwnerUserId, out owner))
                owners[request.OwnerUserId] = owner = await Reading.OwnerAsync(identity, request.OwnerUserId, ct);
            items.Add(new ApprovalListItem(request.Id, request.Operation, Reading.Name(Reading.StatusAt(request, now)), request.Summary,
                Reading.Requester(request), request.CreatedAt, request.ExpiresAt, request.DecidedBySuperadmin
                    && request.Status == ApprovalStatus.Rejected, owner));
        }

        // One entry for the page, not one per request of another user.
        var foreign = page.Items.Count(x => x.OwnerUserId != principal.UserId);
        if (all && foreign > 0)
            await audit.RecordAsync(Reading.Audit(time, principal, ApprovalsAuditActions.SuperadminAccess, AuditOutcome.Succeeded, null,
                new Dictionary<string, string>
                {
                    ["operation"] = "list",
                    ["count"] = foreign.ToString(CultureInfo.InvariantCulture),
                }, sourceAddress), ct);

        var next = page.NextCursor is null ? null : cursors.Protect(principal.UserId, query, page.NextCursor);
        return new ApprovalQueryResult<ApprovalList>(new ApprovalList(items, next));
    }

    private static ApprovalQueryResult<ApprovalList> Failed(string code) => new(null, code);
}

/// <summary>The numbers of the own inbox, also for the superadmin.</summary>
public sealed class GetApprovalSummaryCount(IApprovalRepository repository, TimeProvider time)
{
    public async Task<ApprovalQueryResult<ApprovalCounts>> ExecuteAsync(CurrentPrincipal principal, CancellationToken ct) =>
        Reading.IsWebUser(principal)
            ? new ApprovalQueryResult<ApprovalCounts>(await repository.CountInboxAsync(principal.UserId, time.GetUtcNow(), ct))
            : new ApprovalQueryResult<ApprovalCounts>(null, ApprovalErrorCodes.InteractiveSessionRequired);
}

/// <summary>The detail, with what the approver is shown computed now by the operation.</summary>
public sealed class GetApproval(
    ApprovalOperations operations,
    IApprovalRepository repository,
    IIdentityQueries identity,
    IAuditLog audit,
    IApprovalsSettings settings,
    TimeProvider time)
{
    private static readonly TimeSpan InterruptedWindow = TimeSpan.FromHours(24);

    public async Task<ApprovalQueryResult<ApprovalDetail>> ExecuteAsync(CurrentPrincipal principal, Guid id, string? sourceAddress,
        CancellationToken ct)
    {
        if (!Reading.IsWebUser(principal)) return Failed(ApprovalErrorCodes.InteractiveSessionRequired);
        var request = await repository.GetAsync(id, ct);
        if (request is null) return Failed(ApprovalErrorCodes.NotFound);

        var own = request.OwnerUserId == principal.UserId;
        var superadmin = principal.Role == GlobalRole.Superadmin;
        if (!own)
        {
            await audit.RecordAsync(Reading.Audit(time, principal,
                superadmin ? ApprovalsAuditActions.SuperadminAccess : ApprovalsAuditActions.AccessDenied,
                superadmin ? AuditOutcome.Succeeded : AuditOutcome.Denied, request,
                new Dictionary<string, string> { [superadmin ? "operation" : "reason"] = superadmin ? "get" : ApprovalErrorCodes.NotFound },
                sourceAddress), ct);
            if (!superadmin) return Failed(ApprovalErrorCodes.NotFound);
        }

        var now = time.GetUtcNow();
        var status = Reading.StatusAt(request, now);
        var pending = status == ApprovalStatus.Pending;
        // An operation that no module registers any more has nothing to show and cannot be approved.
        var operation = operations.Find(request.Operation);
        var view = operation is null
            ? new ApprovalView(JsonSerializer.SerializeToElement(new { }), "")
            : await operation.DescribeAsync(principal, JsonSerializer.Deserialize<JsonElement>(request.ParamsJson), ct);

        return new ApprovalQueryResult<ApprovalDetail>(new ApprovalDetail(
            request.Id,
            request.Operation,
            Reading.Name(status),
            request.Summary,
            request.AiTextJson is { } aiText ? AiText.FromStored(aiText) : null,
            Reading.Requester(request),
            request.CreatedAt,
            request.ExpiresAt,
            request.DecidedAt,
            request.DecidedByUserId is { } decider
                ? await DeciderAsync(decider, request.DecidedBySuperadmin, ct)
                : null,
            status == ApprovalStatus.Rejected && request.DecidedBySuperadmin,
            view.Content,
            view.ViewHash,
            pending ? await SimilarAsync(request, ct) : null,
            // The code already goes in its own field.
            Reading.Stored(request.ResultJson) is var stored && stored.FailureCode == request.FailureCode ? stored.Result : stored.Whole,
            request.FailureCode,
            request.ParamsHash,
            request.Version,
            pending && own && operation is not null,
            pending && (own || superadmin),
            operation is not null && SensitiveOperations.Require(operation),
            own ? null : await Reading.OwnerAsync(identity, request.OwnerUserId, ct)));
    }

    private async Task<ApprovalDecider> DeciderAsync(Guid userId, bool superadmin, CancellationToken ct)
    {
        var user = await Reading.OwnerAsync(identity, userId, ct);
        return new ApprovalDecider(user.UserName, user.DisplayName, superadmin);
    }

    // Not stored: found again, leaving this request out.
    private async Task<SimilarInterrupted?> SimilarAsync(ApprovalRequest request, CancellationToken ct)
    {
        var id = await repository.FindRecentInterruptedAsync(request.RequesterCredentialId, request.Operation, request.ParamsHash,
            request.CreatedAt - InterruptedWindow, time.GetUtcNow() - settings.Current.ExecutionTimeout, ct);
        // One still Executing past the limit is dated by when it started.
        return id is { } found && found != request.Id && await repository.GetAsync(found, ct) is { } similar
               && (similar.FinishedAt ?? similar.ExecutingSince) is { } at
            ? new SimilarInterrupted(found, at)
            : null;
    }

    private static ApprovalQueryResult<ApprovalDetail> Failed(string code) => new(null, code);
}
