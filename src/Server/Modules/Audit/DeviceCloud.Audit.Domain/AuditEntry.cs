namespace DeviceCloud.Audit.Domain;

/// <summary>
/// One immutable audit entry (architecture 3: <c>AuditEntry(Id, At, Principal, Action, NodeId?, Details)</c>).
/// <see cref="DetailsJson"/> is a JSON document: outcome, target, source address and the caller's details
/// (layout documented in the Application mapper).
/// </summary>
public sealed class AuditEntry(Guid id, DateTimeOffset at, string principalType, Guid? principalId, string action, Guid? nodeId, string detailsJson)
{
    public Guid Id { get; } = id;
    public DateTimeOffset At { get; } = at;
    public string PrincipalType { get; } = principalType;
    public Guid? PrincipalId { get; } = principalId;
    public string Action { get; } = action;
    public Guid? NodeId { get; } = nodeId;
    public string DetailsJson { get; } = detailsJson;
}
