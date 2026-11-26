using DeviceCloud.Identity.Domain.Errors;

namespace DeviceCloud.Identity.Domain;

/// <summary>
/// A Device as a principal: owner, platform and credential state. <see cref="CredentialId"/> is the Session of kind
/// <c>Device</c> currently valid; null means the credential was lost or invalidated.
/// </summary>
public sealed class Device
{
    public const int MaxNameLength = 100;

    /// <summary><see cref="LastSeenAt"/> is refreshed at most once per this interval.</summary>
    public static readonly TimeSpan LastSeenResolution = TimeSpan.FromMinutes(1);

    public DeviceId Id { get; private set; }
    public UserId UserId { get; private set; }
    public string Name { get; private set; } = "";
    public DevicePlatform Platform { get; private set; }
    public SessionId? CredentialId { get; private set; }
    public DateTimeOffset LinkedAt { get; private set; }
    public DateTimeOffset? RelinkedAt { get; private set; }
    public DateTimeOffset? LastSeenAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public UserId? RevokedByUserId { get; private set; }

    private Device() { }

    /// <summary>Derived: Revoked if <see cref="RevokedAt"/>; RelinkRequired if there is no credential; else Active.</summary>
    public DeviceStatus Status =>
        RevokedAt is not null ? DeviceStatus.Revoked
        : CredentialId is null ? DeviceStatus.RelinkRequired
        : DeviceStatus.Active;

    public static Device Link(DeviceId id, UserId userId, string name, DevicePlatform platform,
        SessionId credential, DateTimeOffset now) => new()
    {
        Id = id, UserId = userId, Name = ValidateName(name), Platform = platform,
        CredentialId = credential, LinkedAt = now,
    };

    public void Rename(string name) => Name = ValidateName(name);

    /// <summary>
    /// Issuing a relink code: only the owner, and only while in RelinkRequired. Anyone else (admins included) gets
    /// <c>device_not_found</c> so the existence of the Device is not revealed.
    /// </summary>
    public void EnsureRelinkCodeCanBeIssuedBy(UserId actor)
    {
        if (actor != UserId) throw new IdentityDomainException(IdentityErrorCodes.DeviceNotFound);
        if (Status != DeviceStatus.RelinkRequired) throw new IdentityDomainException(IdentityErrorCodes.DeviceNotRelinkRequired);
    }

    /// <summary>
    /// Redeeming a relink code: the Device must still be in RelinkRequired, belong to the code's user and match the
    /// platform of the redemption. Every failure is <c>invalid_grant</c>.
    /// </summary>
    public void EnsureRelinkableBy(UserId codeOwner, DevicePlatform platform)
    {
        if (Status != DeviceStatus.RelinkRequired || codeOwner != UserId || platform != Platform)
            throw new IdentityDomainException(IdentityErrorCodes.InvalidGrant);
    }

    /// <summary>Gives the same Device a new credential; keeps its name, platform and <see cref="LinkedAt"/>.</summary>
    public void Relink(SessionId credential, DateTimeOffset now)
    {
        if (Status != DeviceStatus.RelinkRequired) throw new IdentityDomainException(IdentityErrorCodes.InvalidGrant);
        CredentialId = credential;
        RelinkedAt = now;
    }

    /// <summary>
    /// The owner forces RelinkRequired on an Active Device (Q69). Returns the Session that must be revoked. A non-owner
    /// gets <c>device_not_found</c>; an already RelinkRequired or revoked Device, <c>device_not_active</c>.
    /// </summary>
    public SessionId ForceRelink(UserId actor)
    {
        if (actor != UserId) throw new IdentityDomainException(IdentityErrorCodes.DeviceNotFound);
        if (Status != DeviceStatus.Active) throw new IdentityDomainException(IdentityErrorCodes.DeviceNotActive);
        var session = CredentialId!.Value;
        CredentialId = null;
        return session;
    }

    /// <summary>
    /// Refresh-token reuse detected on <paramref name="session"/> (Q64): the credential is dropped only if that Session
    /// is still the current one. Returns whether the Device moved to RelinkRequired.
    /// </summary>
    public bool OnRefreshReuseDetected(SessionId session)
    {
        if (RevokedAt is not null || CredentialId != session) return false;
        CredentialId = null;
        return true;
    }

    /// <summary>Revokes the Device for good (it cannot be reactivated). Returns the Session to revoke, if any.</summary>
    public SessionId? Revoke(UserId by, DateTimeOffset now)
    {
        if (RevokedAt is not null) throw new IdentityDomainException(IdentityErrorCodes.DeviceAlreadyRevoked);
        var session = CredentialId;
        RevokedAt = now;
        RevokedByUserId = by;
        return session;
    }

    /// <summary>Records credential use, at most once per minute. Returns whether it changed.</summary>
    public bool TouchLastSeen(DateTimeOffset now)
    {
        if (LastSeenAt is { } last && now - last < LastSeenResolution) return false;
        LastSeenAt = now;
        return true;
    }

    private static string ValidateName(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxNameLength || trimmed.Any(char.IsControl))
            throw new IdentityDomainException(IdentityErrorCodes.InvalidDeviceName);
        return trimmed;
    }
}
