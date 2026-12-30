using System.Security.Cryptography;
using System.Text;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Passwords;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;
using ContractsRole = DeviceCloud.Identity.Contracts.GlobalRole;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Identity.Application.Invitations;

/// <summary>
/// A user as the administration screens show it. <c>Role</c> and <c>Status</c> are lowercase names on the wire; <c>Locked</c> is
/// whether the lockout is in force at the moment of the query (<c>LockoutEndsAt &gt; now</c>).
/// </summary>
public sealed record UserSummary(Guid Id, string UserName, string DisplayName, string Role, string Status, bool Locked)
{
    internal static UserSummary From(User user, DateTimeOffset now) => new(user.Id.Value, user.UserName.Value, user.DisplayName,
        RoleNames.Name(user.Role), user.Status.ToString().ToLowerInvariant(), user.IsLockedOut(now));
}

/// <summary>The one-time link of an Invitation. It exists only in the response that issues it: the server keeps just the hash of its token.</summary>
public sealed record InvitationLink(string Url, DateTimeOffset ExpiresAt);

internal static class RoleNames
{
    public static string Name(GlobalRole role) => role.ToString().ToLowerInvariant();

    public static bool TryParse(string? value, out GlobalRole role)
    {
        role = GlobalRole.User;
        switch (value)
        {
            case "user": role = GlobalRole.User; return true;
            case "admin": role = GlobalRole.Admin; return true;
            case "superadmin": role = GlobalRole.Superadmin; return true;
            default: return false;
        }
    }
}

/// <summary>256-bit random tokens, shown once; only their SHA-256 digest is stored (identity.md 6.3).</summary>
internal static class InvitationTokens
{
    private const int ByteLength = 32;

    /// <summary>Length of the base64url text of 32 bytes without padding.</summary>
    private const int TextLength = 43;

    public static string Generate() => Base64Url(RandomNumberGenerator.GetBytes(ByteLength));

    /// <summary>The digest of the token text, or <c>null</c> when the text cannot be a token this server issued.</summary>
    public static SecretHash? Hash(string? token)
    {
        if (token is null || token.Length != TextLength || !token.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_'))
            return null;
        return SecretHash.FromBytes(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>Issues an Invitation for a user and builds its link from the canonical public URL; the previous valid one is invalidated by the repository.</summary>
public sealed class InvitationIssuer(IInvitationRepository invitations, IIdentitySettings settings, TimeProvider clock)
{
    public Task<InvitationLink> IssueAsync(User target, InvitationPurpose purpose, UserId createdBy, CancellationToken ct) =>
        IssueAsync(target, purpose, createdBy, settings.Current.CanonicalPublicUrl, ct);

    /// <summary>
    /// Same, but the link uses <paramref name="publicUrl"/>; the caller has already checked that it is one of
    /// <c>Identity:PublicUrls</c> (issue 0040: <c>identity recover --public-url</c>).
    /// </summary>
    public async Task<InvitationLink> IssueAsync(User target, InvitationPurpose purpose, UserId? createdBy, string publicUrl, CancellationToken ct)
    {
        var current = settings.Current;
        var token = InvitationTokens.Generate();
        var hash = InvitationTokens.Hash(token)!.Value;
        var invitation = Invitation.Issue(InvitationId.New(), target.Id, purpose, hash, createdBy, clock.GetUtcNow(), current.InvitationLifetime);
        await invitations.AddAsync(invitation, ct);
        return new InvitationLink($"{publicUrl.TrimEnd('/')}/invitation#{token}", invitation.ExpiresAt);
    }
}

internal static class AccessDenied
{
    public static Task RecordAsync(IAuditLog audit, TimeProvider clock, Guid actorUserId, string code, string operation, Guid? targetId,
        string? sourceAddress, CancellationToken ct) =>
        audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), AuditPrincipal.User(actorUserId), IdentityAuditActions.AccessDenied, AuditOutcome.Denied,
            null, targetId, new Dictionary<string, string> { ["reason"] = code, ["operation"] = operation }, sourceAddress), ct);
}

public sealed record CreateUserCommand(Guid ActorUserId, string? UserName, string? DisplayName, string? Role, string? SourceAddress);

public sealed record CreateUserResult(UserSummary? User, InvitationLink? Invitation, string? ErrorCode)
{
    public bool Succeeded => ErrorCode is null;
}

/// <summary>
/// Use case <c>CreateUser</c> (identity.md 6.3). The role of the actor is read again from the database (defense in depth): a
/// <c>user</c> or an inactive actor is denied <c>insufficient_role</c>; an <c>admin</c> creating a non-<c>user</c> gets <c>role_not_assignable</c>.
/// </summary>
public sealed class CreateUser(IUserRepository users, InvitationIssuer issuer, IAuditLog audit, TimeProvider clock, IIdentityEventPublisher events)
{
    private const string Operation = "user.create";

    public async Task<CreateUserResult> ExecuteAsync(CreateUserCommand command, CancellationToken ct)
    {
        var actor = await users.GetAsync(new UserId(command.ActorUserId), ct);
        if (actor is not { Status: UserStatus.Active, Role: GlobalRole.Admin or GlobalRole.Superadmin })
        {
            await AccessDenied.RecordAsync(audit, clock, command.ActorUserId, IdentityErrorCodes.InsufficientRole, Operation, null, command.SourceAddress, ct);
            return Failed(IdentityErrorCodes.InsufficientRole);
        }

        if (!RoleNames.TryParse(command.Role, out var role))
            return Failed(IdentityErrorCodes.InvalidRole);

        var decision = UserManagementPolicy.EvaluateCreate(actor.Role, role);
        if (!decision.IsAllowed)
        {
            await AccessDenied.RecordAsync(audit, clock, actor.Id.Value, decision.DeniedCode!, Operation, null, command.SourceAddress, ct);
            return Failed(decision.DeniedCode!);
        }

        User user;
        var now = clock.GetUtcNow();
        try
        {
            user = User.Create(UserId.New(), UserName.Create(command.UserName), command.DisplayName ?? "", role, actor.Id, now);
            await users.AddAsync(user, ct);
        }
        catch (IdentityDomainException e) when (e.Code is IdentityErrorCodes.InvalidUserName or IdentityErrorCodes.InvalidDisplayName or IdentityErrorCodes.UsernameTaken)
        {
            return Failed(e.Code);
        }

        // The change is committed: a cancellation from here on must not lose its audit, its events or its result.
        var link = await issuer.IssueAsync(user, InvitationPurpose.Activation, actor.Id, CancellationToken.None);
        var principal = AuditPrincipal.User(actor.Id.Value);
        await audit.RecordAsync(new AuditRecord(now, principal, IdentityAuditActions.UserCreated, AuditOutcome.Succeeded, null, user.Id.Value,
            new Dictionary<string, string> { ["userName"] = user.UserName.Value, ["role"] = RoleNames.Name(role) }, command.SourceAddress), CancellationToken.None);
        await audit.RecordAsync(new AuditRecord(now, principal, IdentityAuditActions.InvitationIssued, AuditOutcome.Succeeded, null, user.Id.Value,
            new Dictionary<string, string> { ["purpose"] = "activation", ["expiresAt"] = link.ExpiresAt.ToString("O") }, command.SourceAddress), CancellationToken.None);
        await events.PublishAsync(new UserCreated(user.Id.Value, UserManagementSupport.ToContracts(user.Role), actor.Id.Value), CancellationToken.None);
        return new CreateUserResult(UserSummary.From(user, now), link, null);
    }

    private static CreateUserResult Failed(string code) => new(null, null, code);
}

public sealed record ReissueInvitationResult(InvitationLink? Invitation, string? ErrorCode)
{
    public bool Succeeded => ErrorCode is null;
}

/// <summary>Use case <c>ReissueActivationInvitation</c>: a new link for a user still pending activation; the previous one stops working.</summary>
public sealed class ReissueActivationInvitation(IUserRepository users, InvitationIssuer issuer, IAuditLog audit, TimeProvider clock, IAdministrationScope scope)
{
    private const string Operation = "invitation.reissue";

    public async Task<ReissueInvitationResult> ExecuteAsync(Guid actorUserId, Guid userId, string? sourceAddress, CancellationToken ct)
    {
        var actor = await users.GetAsync(new UserId(actorUserId), ct);
        if (actor is not { Status: UserStatus.Active, Role: GlobalRole.Admin or GlobalRole.Superadmin })
        {
            await AccessDenied.RecordAsync(audit, clock, actorUserId, IdentityErrorCodes.InsufficientRole, Operation, userId, sourceAddress, ct);
            return new ReissueInvitationResult(null, IdentityErrorCodes.InsufficientRole);
        }

        var target = await users.GetAsync(new UserId(userId), ct);
        if (target is null)
            return new ReissueInvitationResult(null, IdentityErrorCodes.UserNotFound);

        var decision = UserManagementPolicy.Evaluate(new UserManagementActor(actor.Id, actor.Role),
            new UserManagementTarget(target.Id, target.Role, target.Status), UserOperation.ReissueActivationInvitation, activeSuperadminCount: 0,
            targetAssigned: await UserManagementSupport.IsAssignedAsync(scope, actor, target.Id, ct));
        if (!decision.IsAllowed)
        {
            await AccessDenied.RecordAsync(audit, clock, actor.Id.Value, decision.DeniedCode!, Operation, userId, sourceAddress, ct);
            return new ReissueInvitationResult(null, decision.DeniedCode);
        }

        if (target.Status != UserStatus.PendingActivation)
            return new ReissueInvitationResult(null, IdentityErrorCodes.UserNotPending);

        var link = await issuer.IssueAsync(target, InvitationPurpose.Activation, actor.Id, ct);
        await audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), AuditPrincipal.User(actor.Id.Value), IdentityAuditActions.InvitationIssued,
            AuditOutcome.Succeeded, null, target.Id.Value,
            new Dictionary<string, string> { ["purpose"] = "activation", ["expiresAt"] = link.ExpiresAt.ToString("O") }, sourceAddress), ct);
        return new ReissueInvitationResult(link, null);
    }
}

public sealed record InvitationInfo(string UserName, string DisplayName, string Purpose, DateTimeOffset ExpiresAt);

/// <summary>Use case <c>InspectInvitation</c> (anonymous): what the invited person sees before choosing a password. Null is <c>invitation_invalid</c> for every cause.</summary>
public sealed class InspectInvitation(IInvitationRepository invitations, IUserRepository users)
{
    public async Task<InvitationInfo?> ExecuteAsync(string? token, CancellationToken ct)
    {
        var found = await InvitationLookup.FindAsync(invitations, users, token, ct);
        return found is null
            ? null
            : new InvitationInfo(found.Value.User.UserName.Value, found.Value.User.DisplayName,
                found.Value.Invitation.Purpose == InvitationPurpose.Activation ? "activation" : "password_reset", found.Value.Invitation.ExpiresAt);
    }
}

internal static class InvitationLookup
{
    /// <summary>The valid Invitation of that token and its user, if the user is still in the state the purpose needs.</summary>
    public static async Task<(Invitation Invitation, User User)?> FindAsync(IInvitationRepository invitations, IUserRepository users, string? token, CancellationToken ct)
    {
        if (InvitationTokens.Hash(token) is not { } hash)
            return null;
        var invitation = await invitations.FindActiveByTokenHashAsync(hash, ct);
        if (invitation is null)
            return null;
        var user = await users.GetAsync(invitation.UserId, ct);
        var expected = invitation.Purpose == InvitationPurpose.Activation ? UserStatus.PendingActivation : UserStatus.Active;
        return user is not null && user.Status == expected ? (invitation, user) : null;
    }
}

public sealed record AcceptInvitationResult(string? ErrorCode, IReadOnlyList<string> Reasons)
{
    public bool Succeeded => ErrorCode is null;
}

/// <summary>
/// Use case <c>AcceptInvitation</c> (anonymous with the token). The password policy is checked before the Invitation is
/// consumed, so a weak password does not burn the link; the consumption is atomic, so of two simultaneous requests only one wins.
/// An <c>Activation</c> Invitation activates the user; a <c>PasswordReset</c> one replaces the password, unlocks the account,
/// regenerates the SecurityStamp and revokes the user's <c>Pwa</c> and <c>OAuthClient</c> Sessions (Devices and Tokens stay).
/// Once the Invitation is consumed nothing may fail because of a concurrent login: the unlock is one atomic update of
/// <see cref="IUserLockoutStore"/>, and the stamp is retried once on <see cref="IdentityConcurrencyException"/>.
/// </summary>
public sealed class AcceptInvitation(
    IInvitationRepository invitations, IUserRepository users, IUserLockoutStore lockout, IPasswordPolicyValidator passwordPolicy, IPasswordHasher hasher,
    IIdentityProvider provider, IAuditLog audit, TimeProvider clock)
{
    public async Task<AcceptInvitationResult> ExecuteAsync(string? token, string? password, string? sourceAddress, CancellationToken ct)
    {
        var found = await InvitationLookup.FindAsync(invitations, users, token, ct);
        if (found is not { } valid)
            return Invalid();

        var outcome = passwordPolicy.Validate(password, valid.User.UserName.Value);
        if (!outcome.IsValid)
            return new AcceptInvitationResult(IdentityErrorCodes.PasswordPolicyViolation, outcome.Reasons);

        var now = clock.GetUtcNow();
        if (!await invitations.TryConsumeAsync(valid.Invitation.Id, now, PasswordResetNotice.For(valid.Invitation, now), ct))
            return Invalid();

        return valid.Invitation.Purpose == InvitationPurpose.Activation
            ? await ActivateAsync(valid.User, outcome.Normalized!, now, sourceAddress, ct)
            : await ResetAsync(valid.User, outcome.Normalized!, now, sourceAddress, ct);
    }

    private async Task<AcceptInvitationResult> ActivateAsync(User user, string password, DateTimeOffset now, string? sourceAddress, CancellationToken ct)
    {
        await users.SavePasswordCredentialAsync(
            UserCredential.CreatePassword(UserCredentialId.New(), user.Id, hasher.Hash(password), now), ct);
        user.Activate(now);
        await users.UpdateAsync(user, ct);

        await audit.RecordAsync(new AuditRecord(now, AuditPrincipal.User(user.Id.Value), IdentityAuditActions.InvitationAccepted, AuditOutcome.Succeeded,
            null, user.Id.Value, new Dictionary<string, string> { ["purpose"] = "activation" }, sourceAddress), ct);
        return new AcceptInvitationResult(null, []);
    }

    private async Task<AcceptInvitationResult> ResetAsync(User user, string password, DateTimeOffset now, string? sourceAddress, CancellationToken ct)
    {
        var phc = hasher.Hash(password);
        var credential = await users.GetPasswordCredentialAsync(user.Id, ct)
            ?? UserCredential.CreatePassword(UserCredentialId.New(), user.Id, phc, now);
        credential.ChangePassword(phc, now);
        await users.SavePasswordCredentialAsync(credential, ct);
        await lockout.UnlockAsync(user.Id, ct);
        try
        {
            user.AcceptPasswordReset();
            await users.UpdateAsync(user, ct);
        }
        catch (IdentityConcurrencyException)
        {
            // A login counted on the row in between (the Invitation is already consumed, so this must not fail). UnlockAsync rereads
            // the user tracked by this scope with its new values and RowVersion and undoes that failure; then the stamp again.
            await lockout.UnlockAsync(user.Id, ct);
            user.AcceptPasswordReset();
            await users.UpdateAsync(user, ct);
        }

        var principal = AuditPrincipal.User(user.Id.Value);
        await audit.RecordAsync(new AuditRecord(now, principal, IdentityAuditActions.InvitationAccepted, AuditOutcome.Succeeded,
            null, user.Id.Value, new Dictionary<string, string> { ["purpose"] = "password_reset" }, sourceAddress), ct);
        await audit.RecordAsync(new AuditRecord(now, principal, IdentityAuditActions.PasswordChanged, AuditOutcome.Succeeded,
            null, user.Id.Value, new Dictionary<string, string> { ["via"] = "reset" }, sourceAddress), ct);
        try
        {
            await provider.RevokeSessionsAsync(new SessionQuery { UserId = user.Id, Kinds = [SessionKind.Pwa, SessionKind.OAuthClient] }, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The regenerated stamp already invalidates those Sessions on their next use; the failure is audited, not fatal.
            await audit.RecordAsync(new AuditRecord(now, principal, IdentityAuditActions.SessionRevocationFailed, AuditOutcome.Failed, null,
                user.Id.Value, new Dictionary<string, string> { ["reason"] = "password_reset" }, sourceAddress), ct);
        }

        return new AcceptInvitationResult(null, []);
    }

    private static AcceptInvitationResult Invalid() => new(IdentityErrorCodes.InvitationInvalid, []);
}

/// <summary>Policy <c>AdminOrAbove</c> / <c>Superadmin</c> of the API: the role of the principal (refreshed on every request, issue 0024) must reach the minimum.</summary>
public sealed class CheckGlobalRole(IAuditLog audit, TimeProvider clock)
{
    /// <returns><c>null</c> when it passes; <c>insufficient_role</c> (audited as <c>identity.access.denied</c>) otherwise.</returns>
    public async Task<string?> ExecuteAsync(CurrentPrincipal principal, ContractsRole minimum, string operation, string? sourceAddress, CancellationToken ct)
    {
        if (principal.Role >= minimum)
            return null;
        await AccessDenied.RecordAsync(audit, clock, principal.UserId, IdentityErrorCodes.InsufficientRole, operation, null, sourceAddress, ct);
        return IdentityErrorCodes.InsufficientRole;
    }
}
