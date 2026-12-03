using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Passwords;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;

namespace DeviceCloud.Identity.Application.Setup;

/// <summary>
/// One-time installation code of the first-start wizard (Q23). The adapter keeps it in memory only; it is regenerated on
/// every start while the first start is pending and invalidated when the wizard completes.
/// </summary>
public interface IInstallationCodeStore
{
    /// <summary>Constant-time comparison after normalizing what was typed; false when there is no valid code. Never consumes it.</summary>
    bool Verify(string? code);

    /// <summary>Makes the current code (if any) worthless; called once the first start completes.</summary>
    void Invalidate();
}

public sealed record SetupStatus(bool SetupRequired);

/// <summary>Use case <c>GetSetupStatus</c>: whether the wizard is still needed. Anonymous; never reveals the code.</summary>
public sealed class GetSetupStatus(IInstallationRepository installation)
{
    public async Task<SetupStatus> ExecuteAsync(CancellationToken ct) => new(!await installation.IsCompletedAsync(ct));
}

public sealed record CompleteSetupCommand(string? InstallationCode, string? UserName, string? DisplayName, string? Password, string? SourceAddress);

/// <summary>Outcome of <see cref="CompleteSetup"/>: the new superadmin, or one of the stable codes of identity.md section 5.</summary>
public sealed record CompleteSetupResult(Guid? UserId, string? ErrorCode, IReadOnlyList<string> Reasons)
{
    public bool Succeeded => ErrorCode is null;

    public static CompleteSetupResult Created(Guid userId) => new(userId, null, []);

    public static CompleteSetupResult Failed(string code, IReadOnlyList<string>? reasons = null) => new(null, code, reasons ?? []);
}

/// <summary>
/// Use case <c>CompleteSetup</c> (identity.md 6.2). Order matters: an existing Installation answers
/// <c>setup_already_completed</c> first; then the installation code (denied and audited, never consumed on failure);
/// then the user name and the password policy; finally the atomic creation of Installation + superadmin.
/// </summary>
public sealed class CompleteSetup(
    IInstallationRepository installation,
    IInstallationCodeStore codes,
    IPasswordPolicyValidator passwordPolicy,
    IPasswordHasher hasher,
    IAuditLog audit,
    TimeProvider clock,
    IIdentityEventPublisher events)
{
    public async Task<CompleteSetupResult> ExecuteAsync(CompleteSetupCommand command, CancellationToken ct)
    {
        if (await installation.IsCompletedAsync(ct))
            return CompleteSetupResult.Failed(IdentityErrorCodes.SetupAlreadyCompleted);

        if (!codes.Verify(command.InstallationCode))
        {
            // The attempt is recorded without the code that was typed.
            await audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), AuditPrincipal.Anonymous, IdentityAuditActions.AccessDenied,
                AuditOutcome.Denied, null, null, new Dictionary<string, string> { ["reason"] = IdentityErrorCodes.InstallationCodeInvalid, ["operation"] = "setup" },
                command.SourceAddress), ct);
            return CompleteSetupResult.Failed(IdentityErrorCodes.InstallationCodeInvalid);
        }

        UserName userName;
        var now = clock.GetUtcNow();
        User superadmin;
        try
        {
            userName = UserName.Create(command.UserName);
            superadmin = User.CreateSuperadmin(UserId.New(), userName, command.DisplayName ?? "", now);
        }
        catch (IdentityDomainException e) when (e.Code is IdentityErrorCodes.InvalidUserName or IdentityErrorCodes.InvalidDisplayName)
        {
            return CompleteSetupResult.Failed(e.Code);
        }

        var outcome = passwordPolicy.Validate(command.Password, userName.Value);
        if (!outcome.IsValid)
            return CompleteSetupResult.Failed(IdentityErrorCodes.PasswordPolicyViolation, outcome.Reasons);

        var credential = UserCredential.CreatePassword(UserCredentialId.New(), superadmin.Id, hasher.Hash(outcome.Normalized!), now);
        bool created;
        try
        {
            created = await installation.TryCompleteAsync(superadmin, credential, ct);
        }
        catch (IdentityDomainException e) when (e.Code == IdentityErrorCodes.UsernameTaken)
        {
            created = false; // another request created a user first: the wizard is over
        }

        if (!created)
            return CompleteSetupResult.Failed(IdentityErrorCodes.SetupAlreadyCompleted);

        codes.Invalidate();
        var details = new Dictionary<string, string> { ["userName"] = superadmin.UserName.Value, ["role"] = "superadmin" };
        await audit.RecordAsync(new AuditRecord(now, AuditPrincipal.Anonymous, IdentityAuditActions.SetupCompleted,
            AuditOutcome.Succeeded, null, superadmin.Id.Value, details, command.SourceAddress), ct);
        await audit.RecordAsync(new AuditRecord(now, AuditPrincipal.Anonymous, IdentityAuditActions.UserCreated,
            AuditOutcome.Succeeded, null, superadmin.Id.Value, details, command.SourceAddress), ct);
        await events.PublishAsync(new UserCreated(superadmin.Id.Value, DeviceCloud.Identity.Contracts.GlobalRole.Superadmin, null), ct);
        return CompleteSetupResult.Created(superadmin.Id.Value);
    }
}
