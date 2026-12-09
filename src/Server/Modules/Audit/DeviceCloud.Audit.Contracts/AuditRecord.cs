namespace DeviceCloud.Audit.Contracts;

public enum AuditPrincipalType { User, Device, Token, Anonymous, System }

public enum AuditOutcome { Succeeded, Failed, Denied }

/// <summary>Who did it. <see cref="OnBehalfOfUserId"/> is set when a Token or Device acts for a user.</summary>
public sealed record AuditPrincipal(AuditPrincipalType Type, Guid? Id = null, Guid? OnBehalfOfUserId = null)
{
    public static AuditPrincipal Anonymous { get; } = new(AuditPrincipalType.Anonymous);

    public static AuditPrincipal System { get; } = new(AuditPrincipalType.System);

    public static AuditPrincipal User(Guid id) => new(AuditPrincipalType.User, id);

    public static AuditPrincipal Device(Guid id, Guid? ownerUserId = null) => new(AuditPrincipalType.Device, id, ownerUserId);

    public static AuditPrincipal Token(Guid id, Guid? ownerUserId = null) => new(AuditPrincipalType.Token, id, ownerUserId);
}

/// <param name="Details">Free-form facts without secrets: keys such as password, token, code, secret or authorization are rejected.</param>
public sealed record AuditRecord(
    DateTimeOffset At,
    AuditPrincipal Principal,
    string Action,
    AuditOutcome Outcome,
    Guid? NodeId,
    Guid? TargetId,
    IReadOnlyDictionary<string, string> Details,
    string? SourceAddress)
{
    /// <summary>
    /// Space the entry belongs to (additive, issue 0089). Optional: when it is missing and <see cref="NodeId"/> is set, Audit resolves it
    /// with <c>IStorageQueries.GetNodeLocationAsync</c> at write time.
    /// </summary>
    public Guid? SpaceId { get; init; }
}

/// <summary>A programming error: the caller built an <see cref="AuditRecord"/> that must never reach storage.</summary>
public sealed class InvalidAuditRecordException(string message) : InvalidOperationException(message);
