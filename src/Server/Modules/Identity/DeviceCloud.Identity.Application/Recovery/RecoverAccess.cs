using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Passwords;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Identity.Application.Recovery;

public sealed record RecoverAccessResult(InvitationLink? Link, string? ErrorCode)
{
    public bool Succeeded => ErrorCode is null;
}

/// <summary>
/// Use case <c>RecoverAccess</c> (identity.md 5; issue 0040, Q32): out-of-band recovery of a superadmin, reachable only from the
/// command line of the Host (<c>identity recover</c>), never from the API. It unlocks through <see cref="AccountUnlock"/>, the same
/// operation as <see cref="UnlockUser"/>, and issues a <c>PasswordReset</c> Invitation (the repository invalidates the earlier valid
/// ones of the user); accepting it goes through <c>AcceptInvitation</c> like any reset. Audited as <c>identity.recovery.used</c> with
/// the <c>system</c> principal. A refusal changes nothing and is not audited (decision of the agent).
/// </summary>
public sealed class RecoverAccess(IUserRepository users, AccountUnlock unlock, InvitationIssuer issuer, IIdentitySettings settings,
    IAuditLog audit, TimeProvider clock)
{
    public async Task<RecoverAccessResult> ExecuteAsync(string? userName, string? publicUrl, CancellationToken ct)
    {
        var current = settings.Current;
        string origin;
        if (publicUrl is null)
            origin = current.CanonicalPublicUrl;
        else if (current.PublicUrls.FirstOrDefault(u => string.Equals(u.TrimEnd('/'), publicUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                 is { } configured)
            origin = configured.TrimEnd('/'); // the configured spelling, not the one typed by the operator
        else
            return Failure(IdentityErrorCodes.PublicUrlNotConfigured);

        if (!UserName.TryCreate(userName, out var name) || await users.FindByUserNameAsync(name.Normalized, ct) is not { } user)
            return Failure(IdentityErrorCodes.UserNotFound);
        if (user.Role != GlobalRole.Superadmin)
            return Failure(IdentityErrorCodes.UserNotSuperadmin);
        if (user.Status != UserStatus.Active)
            return Failure(IdentityErrorCodes.UserNotActive);

        await unlock.ExecuteAsync(user, ct);
        // A recovery has no issuer: CreatedByUserId stays null (identity.md: IssuedByUserId null; E5 and E9 tell recoveries apart by it).
        var link = await issuer.IssueAsync(user, InvitationPurpose.PasswordReset, createdBy: null, origin, ct);
        await audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), AuditPrincipal.System, IdentityAuditActions.RecoveryUsed, AuditOutcome.Succeeded,
            null, user.Id.Value, new Dictionary<string, string>
            {
                ["userName"] = user.UserName.Value,
                ["expiresAt"] = link.ExpiresAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            }, null), ct);
        return new RecoverAccessResult(link, null);
    }

    private static RecoverAccessResult Failure(string code) => new(null, code);
}
