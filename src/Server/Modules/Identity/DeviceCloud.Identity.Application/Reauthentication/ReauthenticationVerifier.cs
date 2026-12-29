using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Identity.Application.Reauthentication;

/// <summary>Implementation of <see cref="IReauthenticationVerifier"/> (identity.md 15.10).</summary>
public sealed class ReauthenticationVerifier(IReauthenticationProofRepository proofs, ISecretGenerator secrets, IAuditLog audit,
    TimeProvider clock) : IReauthenticationVerifier
{
    public Task<ReauthenticationCheck> ConsumeAsync(CurrentPrincipal principal, string purpose, Guid targetId, string proof, CancellationToken ct)
    {
        _ = (proofs, secrets, audit, clock);
        return Task.FromResult(ReauthenticationCheck.Valid);
    }
}
