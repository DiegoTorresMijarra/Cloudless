namespace DeviceCloud.Identity.Contracts;

/// <summary>Why a proof of reauthentication was not accepted.</summary>
public enum ReauthenticationFailure
{
    Unknown,
    Expired,
    Consumed,
    OtherSession,
    OtherTarget,
}

/// <summary>Result of <see cref="IReauthenticationVerifier.ConsumeAsync"/>: valid when there is no <see cref="Failure"/>.</summary>
public sealed record ReauthenticationCheck(ReauthenticationFailure? Failure)
{
    public bool IsValid => Failure is null;
    public static ReauthenticationCheck Valid { get; } = new((ReauthenticationFailure?)null);
    public static ReauthenticationCheck Invalid(ReauthenticationFailure reason) => new(reason);
}

/// <summary>
/// Consumes a proof of reauthentication (ADR-0037, identity.md 15.10). The proof is used once and only by the user and Session that asked
/// for it, for the same purpose and object. A rejected proof is not consumed.
/// </summary>
public interface IReauthenticationVerifier
{
    Task<ReauthenticationCheck> ConsumeAsync(CurrentPrincipal principal, string purpose, Guid targetId, string proof, CancellationToken ct);
}
