using DeviceCloud.Identity.Domain.Errors;

namespace DeviceCloud.Identity.Domain;

/// <summary>Single-use, expiring link that lets a user set a password. Only the hash of its secret is kept.</summary>
public sealed class Invitation
{
    public InvitationId Id { get; private set; }
    public UserId UserId { get; private set; }
    public InvitationPurpose Purpose { get; private set; }
    public SecretHash TokenHash { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    /// <summary>Who issued it; null for the out-of-band recovery of issue 0040 (identity.md: IssuedByUserId null).</summary>
    public UserId? CreatedByUserId { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? ConsumedAt { get; private set; }
    public DateTimeOffset? InvalidatedAt { get; private set; }

    private Invitation() { }

    public static Invitation Issue(InvitationId id, UserId userId, InvitationPurpose purpose, SecretHash tokenHash,
        UserId? createdBy, DateTimeOffset now, TimeSpan lifetime)
    {
        if (lifetime <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(lifetime));
        return new Invitation
        {
            Id = id, UserId = userId, Purpose = purpose, TokenHash = tokenHash,
            CreatedAt = now, CreatedByUserId = createdBy, ExpiresAt = now + lifetime,
        };
    }

    public bool IsValid(DateTimeOffset now) => ConsumedAt is null && InvalidatedAt is null && ExpiresAt > now;

    /// <summary>Consumes the Invitation once; if it is consumed, invalidated or expired, fails and changes nothing.</summary>
    public void Consume(DateTimeOffset now)
    {
        if (!IsValid(now)) throw new IdentityDomainException(IdentityErrorCodes.InvitationInvalid);
        ConsumedAt = now;
    }

    /// <summary>Invalidates a still-valid Invitation (a newer one replaces it); otherwise nothing changes.</summary>
    public void Invalidate(DateTimeOffset now)
    {
        if (IsValid(now)) InvalidatedAt = now;
    }
}
