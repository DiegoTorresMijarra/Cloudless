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
    /// <summary>The nonce outlives its token by this much, so that a purge never frees one that is still valid.</summary>
    private static readonly TimeSpan NonceMargin = TimeSpan.FromMinutes(1);

    public Task<string> IssueAsync(CurrentPrincipal requester, string tool, string paramsHash, CancellationToken ct)
    {
        if (RequestApproval.CredentialOf(requester, out var credential) is not null)
        {
            throw new InvalidOperationException("Only an AI credential is asked for a confirmation.");
        }

        var payload = new ConfirmationPayload(Guid.NewGuid(), credential.Id, tool, paramsHash, time.GetUtcNow());
        return Task.FromResult(protector.Protect(payload, settings.Lifetime));
    }

    /// <summary>The nonce is consumed last: a call that does not match leaves the confirmation unspent.</summary>
    public async Task<ConfirmationRedemption> RedeemAsync(CurrentPrincipal requester, string tool, string paramsHash, string token,
        CancellationToken ct)
    {
        if (protector.Unprotect(token) is not { } confirmation)
        {
            return Rejected(ConfirmationRejectionReasons.BadSignature);
        }

        var (payload, expiresAt) = confirmation;
        if (time.GetUtcNow() >= expiresAt)
        {
            return Rejected(ConfirmationRejectionReasons.Expired);
        }

        if (RequestApproval.CredentialOf(requester, out var credential) is not null || credential.Id != payload.CredentialId)
        {
            return Rejected(ConfirmationRejectionReasons.OtherCredential);
        }

        if (!string.Equals(tool, payload.Tool, StringComparison.Ordinal))
        {
            return Rejected(ConfirmationRejectionReasons.OtherTool);
        }

        if (!string.Equals(paramsHash, payload.ParamsHash, StringComparison.Ordinal))
        {
            return Rejected(ConfirmationRejectionReasons.ParamsChanged);
        }

        return await nonces.TryConsumeAsync(payload.Jti, payload.CredentialId, expiresAt + NonceMargin, ct)
            ? new ConfirmationRedemption.Valid()
            : Rejected(ConfirmationRejectionReasons.Replayed);
    }

    private static ConfirmationRedemption.Invalid Rejected(string reason) => new(reason);
}
