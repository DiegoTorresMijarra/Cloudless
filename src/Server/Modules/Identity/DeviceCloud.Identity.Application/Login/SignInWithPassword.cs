using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.Login;

/// <summary>What the login endpoint needs to open the cookie: only primitives, so inbound adapters do not touch the Domain.</summary>
public sealed record PasswordSignIn(Guid UserId, string Role, string SecurityStamp, string CredentialVersion);

/// <summary>Password login for the PWA (<c>POST /api/auth/login</c>). <c>null</c> means "invalid credentials", whatever the cause.</summary>
public sealed class SignInWithPassword(IIdentityGrantService grants)
{
    public async Task<PasswordSignIn?> ExecuteAsync(string? userName, string? password, string? sourceAddress, CancellationToken ct)
    {
        var login = new PasswordLogin(userName ?? "", password ?? "", new ClientId(IdentityAuthentication.PwaClientId), sourceAddress);
        return await grants.AuthenticatePasswordAsync(login, ct) is GrantDecision.Granted granted
            ? new PasswordSignIn(granted.Subject.UserId.Value, granted.Subject.Role.ToString().ToLowerInvariant(), granted.Subject.SecurityStamp,
                granted.Subject.CredentialVersion ?? "")
            : null;
    }
}
