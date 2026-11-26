using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.Login;

/// <summary>Facade the OpenIddict adapter calls during the flows. Device link redemption (0028) and reuse handling (0024) are not here yet.</summary>
public sealed class IdentityGrantService(AuthenticatePassword authenticate, ValidateSession validate) : IIdentityGrantService
{
    public Task<GrantDecision> AuthenticatePasswordAsync(PasswordLogin login, CancellationToken ct) => authenticate.ExecuteAsync(login, ct);

    public Task<GrantDecision> ValidateSessionAsync(SessionSubject subject, CancellationToken ct) => validate.ExecuteAsync(subject, ct);

    public Task<GrantDecision> RedeemDeviceLinkCodeAsync(DeviceLinkRedemption redemption, CancellationToken ct) =>
        throw new NotImplementedException("Device link redemption is implemented in issue 0028.");

    public Task OnRefreshTokenReuseDetectedAsync(SessionId session, SessionSubject subject, CancellationToken ct) =>
        throw new NotImplementedException("Refresh token reuse handling is implemented in issue 0024.");
}
