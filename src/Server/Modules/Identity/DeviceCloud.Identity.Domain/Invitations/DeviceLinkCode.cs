using DeviceCloud.Identity.Domain.Errors;

namespace DeviceCloud.Identity.Domain;

/// <summary>
/// Short single-use code a signed-in user generates and a Device redeems for its credential. With
/// <see cref="TargetDeviceId"/> it is a relink code for an existing Device in <see cref="DeviceStatus.RelinkRequired"/>.
/// </summary>
public sealed class DeviceLinkCode
{
    public DeviceLinkCodeId Id { get; private set; }
    public UserId UserId { get; private set; }
    public SecretHash CodeHash { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DeviceId? TargetDeviceId { get; private set; }
    public DateTimeOffset? RedeemedAt { get; private set; }
    public DeviceId? RedeemedDeviceId { get; private set; }
    public DateTimeOffset? InvalidatedAt { get; private set; }

    private DeviceLinkCode() { }

    /// <param name="targetDeviceId">Null to link a new Device; the Device to relink otherwise.</param>
    public static DeviceLinkCode Issue(DeviceLinkCodeId id, UserId userId, SecretHash codeHash, DateTimeOffset now,
        TimeSpan lifetime, DeviceId? targetDeviceId = null)
    {
        if (lifetime <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(lifetime));
        return new DeviceLinkCode
        {
            Id = id, UserId = userId, CodeHash = codeHash, CreatedAt = now, ExpiresAt = now + lifetime,
            TargetDeviceId = targetDeviceId,
        };
    }

    public bool IsRelinkCode => TargetDeviceId is not null;

    public bool IsValid(DateTimeOffset now) => RedeemedAt is null && InvalidatedAt is null && ExpiresAt > now;

    /// <summary>Redeems the code once; unknown reasons are all <c>invalid_grant</c> and the state does not change.</summary>
    public void Redeem(DateTimeOffset now, DeviceId deviceId)
    {
        if (!IsValid(now)) throw new IdentityDomainException(IdentityErrorCodes.InvalidGrant);
        if (TargetDeviceId is { } target && target != deviceId)
            throw new IdentityDomainException(IdentityErrorCodes.InvalidGrant);
        RedeemedAt = now;
        RedeemedDeviceId = deviceId;
    }

    public void Invalidate(DateTimeOffset now)
    {
        if (IsValid(now)) InvalidatedAt = now;
    }
}

/// <summary>Single row recording that the first start is completed.</summary>
public sealed class Installation
{
    public const int SingletonId = 1;

    public int Id { get; private set; } = SingletonId;
    public DateTimeOffset CompletedAt { get; private set; }
    public UserId SuperadminUserId { get; private set; }

    private Installation() { }

    public static Installation Complete(UserId superadminUserId, DateTimeOffset now) =>
        new() { CompletedAt = now, SuperadminUserId = superadminUserId };
}
