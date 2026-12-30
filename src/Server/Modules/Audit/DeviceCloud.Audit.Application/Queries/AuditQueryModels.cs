namespace DeviceCloud.Audit.Application.Queries;

/// <summary>The query as the adapter received it (raw text), so that every validation lives in the use case (<c>invalid_audit_query</c>).</summary>
public sealed record AuditQueryRequest(
    string? From, string? To, string? Action, string? PrincipalType, string? PrincipalId, string? NodeId, string? SpaceId,
    string? TargetId, string? TargetCreatedBy, string? Outcome, string? Cursor, string? Limit, string? ApprovalId = null);

/// <summary>Validated filters. <see cref="ActionIsPrefix"/> is true for <c>storage.*</c>: <see cref="Action"/> then holds the prefix without the asterisk.</summary>
public sealed record AuditFilter(
    DateTimeOffset? From, DateTimeOffset? To, string? Action, bool ActionIsPrefix, string? PrincipalType, Guid? PrincipalId,
    Guid? NodeId, Guid? SpaceId, Guid? TargetId, string? Outcome, Guid? ApprovalId = null);

/// <summary>
/// What the caller may see. <see cref="Unrestricted"/> is the superadmin; otherwise an entry is visible when its Space is in
/// <see cref="SpaceIds"/>, or its principal's user or its target is in <see cref="UserIds"/> (the assigned users and the admin itself).
/// </summary>
public sealed record AuditVisibility(bool Unrestricted, IReadOnlyList<Guid> SpaceIds, IReadOnlyList<Guid> UserIds)
{
    public static AuditVisibility All { get; } = new(true, [], []);
}

/// <summary>Position after which a page continues: the <c>(At, Id)</c> of the last entry of the previous page.</summary>
public sealed record AuditCursor(DateTimeOffset At, Guid Id);

/// <param name="TargetIds">When set (Q62 <c>targetCreatedBy</c>), the target must be one of them; it only narrows, never widens, the visibility.</param>
public sealed record AuditQuery(AuditFilter Filter, IReadOnlyList<Guid>? TargetIds, AuditVisibility Visibility, AuditCursor? After, int Take);

public sealed record AuditEntryView(
    Guid Id, DateTimeOffset At, DateTimeOffset LastAt, int RepeatCount, string PrincipalType, Guid? PrincipalId, Guid? PrincipalUserId,
    string Action, string Outcome, Guid? NodeId, Guid? SpaceId, Guid? TargetId, string? SourceAddress, string DetailsJson);

public sealed record AuditPage(IReadOnlyList<AuditEntryView> Items, string? NextCursor);

public sealed record AuditQueryResult(AuditPage? Page, string? Error)
{
    public bool Succeeded => Error is null;
    public static AuditQueryResult Ok(AuditPage page) => new(page, null);
    public static AuditQueryResult Fail(string error) => new(null, error);
}

public static class AuditQueryErrors
{
    public const string InvalidAuditQuery = "invalid_audit_query";
    public const string InvalidCursor = "invalid_cursor";
    public const string InsufficientRole = "insufficient_role";
    public const string InteractiveSessionRequired = "interactive_session_required";
}

/// <summary>Limits of the query. Keys <c>Audit:PageMaxSize</c> and <c>Audit:QueryMaxRangeDays</c>.</summary>
public sealed record AuditQuerySettings(int PageMaxSize, int QueryMaxRangeDays)
{
    public const int DefaultPageMaxSize = 500;
    public const int MinPageMaxSize = 50;
    public const int MaxPageMaxSize = 5000;
    public const int DefaultQueryMaxRangeDays = 366;
    public const int MinQueryMaxRangeDays = 1;
    public const int MaxQueryMaxRangeDays = 3650;

    public static AuditQuerySettings Default { get; } = new(DefaultPageMaxSize, DefaultQueryMaxRangeDays);

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (PageMaxSize is < MinPageMaxSize or > MaxPageMaxSize)
            errors.Add($"Audit:PageMaxSize must be between {MinPageMaxSize} and {MaxPageMaxSize} (got {PageMaxSize}).");
        if (QueryMaxRangeDays is < MinQueryMaxRangeDays or > MaxQueryMaxRangeDays)
            errors.Add($"Audit:QueryMaxRangeDays must be between {MinQueryMaxRangeDays} and {MaxQueryMaxRangeDays} (got {QueryMaxRangeDays}).");
        return errors;
    }
}
