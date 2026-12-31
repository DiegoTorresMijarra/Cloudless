namespace DeviceCloud.Identity.Contracts;

/// <summary>A domain event of the Identity module, published in process after the commit (identity.md 7.1, Q36).</summary>
public interface IIdentityEvent;

/// <summary>Handler of an Identity event. Handlers must be idempotent; a failing handler is logged and never affects the use case.</summary>
public interface IIdentityEventHandler<in TEvent> where TEvent : IIdentityEvent
{
    Task HandleAsync(TEvent @event, CancellationToken ct);
}

/// <summary>A Token was revoked by its owner or by an administrator (issue 0031); revoking all Tokens of a user publishes one per Token only when the caller asks for it.</summary>
public sealed record TokenRevoked(Guid TokenId, Guid OwnerUserId) : IIdentityEvent;

/// <summary>The global role of a user changed (issue 0026).</summary>
public sealed record UserRoleChanged(Guid UserId, GlobalRole OldRole, GlobalRole NewRole, Guid ChangedBy) : IIdentityEvent;

/// <summary>
/// A user was created (issues 0021 and 0025, identity.md 7.1). <c>CreatedBy</c> is the superadmin or admin who called <c>CreateUser</c>;
/// null for the first superadmin of the setup wizard. Consumers: Storage creates the personal Space, Authorization the automatic assignment.
/// </summary>
public sealed record UserCreated(Guid UserId, GlobalRole Role, Guid? CreatedBy) : IIdentityEvent;

/// <summary>A Device was revoked for good (issue 0029); its Session is already revoked and its relink code invalidated.</summary>
public sealed record DeviceRevoked(Guid DeviceId, Guid UserId) : IIdentityEvent;

/// <summary>A Device was linked with a code and got its credential (issue 0028). <c>Platform</c> is <c>android</c>, <c>windows</c> or <c>linux</c>.</summary>
public sealed record DeviceLinked(Guid DeviceId, Guid UserId, string Platform) : IIdentityEvent;

/// <summary>
/// A user was deactivated (issue 0033): their Devices and Tokens are already revoked (one <see cref="DeviceRevoked"/> and one
/// <see cref="TokenRevoked"/> are published for each), their Sessions revoked or about to be, and their data untouched.
/// </summary>
public sealed record UserDeactivated(Guid UserId, Guid DeactivatedBy) : IIdentityEvent;

/// <summary>A deactivated user was reactivated (issue 0033): Active again, or PendingActivation if they never had a password. Revoked Devices and Tokens stay revoked.</summary>
public sealed record UserReactivated(Guid UserId) : IIdentityEvent;

/// <summary>A client grant was revoked (by its user, by the deactivation of the user or by disabling the client); its Sessions are revoked (identity.md 15.4).</summary>
public sealed record ClientGrantRevoked(Guid GrantId, Guid UserId, string ClientId) : IIdentityEvent;

/// <summary>An OAuth client was disabled; its grants are revoked, one <see cref="ClientGrantRevoked"/> for each (identity.md 15.4).</summary>
public sealed record OAuthClientDisabled(string ClientId) : IIdentityEvent;
