namespace DeviceCloud.Audit.Domain;

/// <summary>
/// One audit entry (architecture 3: <c>AuditEntry(Id, At, Principal, Action, NodeId?, Details)</c>), extended by issue 0089 with its own columns.
/// <see cref="DetailsJson"/> is a JSON document: outcome, target, source address and the caller's details
/// (layout documented in the Application mapper); the columns repeat those facts to query and index them.
/// Entries are inserted once; only the repeat counter and <see cref="LastAt"/> of an aggregated entry change (authorization.md 8.3).
/// </summary>
public sealed class AuditEntry(
    Guid id, DateTimeOffset at, string principalType, Guid? principalId, string action, Guid? nodeId, string detailsJson,
    string outcome, Guid? targetId, string? sourceAddress, Guid? spaceId, Guid? principalUserId,
    string? aggregationKey, DateTimeOffset? windowStart, int repeatCount, DateTimeOffset lastAt)
{
    public Guid Id { get; } = id;
    public DateTimeOffset At { get; } = at;
    public string PrincipalType { get; } = principalType;
    public Guid? PrincipalId { get; } = principalId;
    public string Action { get; } = action;
    public Guid? NodeId { get; } = nodeId;
    public string DetailsJson { get; } = detailsJson;
    public string Outcome { get; } = outcome;
    public Guid? TargetId { get; } = targetId;
    public string? SourceAddress { get; } = sourceAddress;
    public Guid? SpaceId { get; } = spaceId;

    /// <summary>The user that owns the principal: the user itself, or the user a Token or Device acts for. Null for System and Anonymous.</summary>
    public Guid? PrincipalUserId { get; } = principalUserId;

    /// <summary>SHA-256 (hex) of the aggregation key; null for entries that are never aggregated.</summary>
    public string? AggregationKey { get; } = aggregationKey;

    public DateTimeOffset? WindowStart { get; } = windowStart;
    public int RepeatCount { get; } = repeatCount;
    public DateTimeOffset LastAt { get; } = lastAt;
}
