using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Settings;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Approvals.Application.Requests;

/// <summary>The token of an MRTR confirmation (approvals.md section 6.6).</summary>
public sealed class Confirmations(
    IConfirmationProtector protector,
    IConfirmationNonceStore nonces,
    IConfirmationSettings settings,
    TimeProvider time)
{
    public Task<string> IssueAsync(CurrentPrincipal requester, string tool, string paramsHash, CancellationToken ct)
    {
        _ = (protector, nonces, settings, time);
        return Task.FromResult(string.Empty);
    }

    public Task<ConfirmationRedemption> RedeemAsync(CurrentPrincipal requester, string tool, string paramsHash, string token,
        CancellationToken ct) => Task.FromResult<ConfirmationRedemption>(new ConfirmationRedemption.Invalid("not_implemented"));
}
