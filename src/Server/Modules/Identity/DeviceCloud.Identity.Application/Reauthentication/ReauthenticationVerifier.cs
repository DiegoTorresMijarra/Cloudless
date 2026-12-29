using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.Reauthentication;

/// <summary>Implementation of <see cref="IReauthenticationVerifier"/> (identity.md 15.10).</summary>
public sealed class ReauthenticationVerifier(IReauthenticationProofRepository proofs, ISecretGenerator secrets, IAuditLog audit,
    TimeProvider clock) : IReauthenticationVerifier
{
    public async Task<ReauthenticationCheck> ConsumeAsync(CurrentPrincipal principal, string purpose, Guid targetId, string proof,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var hash = secrets.HashToken(proof ?? "");
        var userId = new UserId(principal.UserId);
        SessionId? sessionId = principal.Type == PrincipalType.User && principal.SessionId is { } id ? new SessionId(id) : null;

        // One conditional update with every condition; the reason is read afterwards and only when nothing was updated.
        if (sessionId is { } session && await proofs.TryConsumeAsync(hash, userId, session, purpose, targetId, now, ct))
            return ReauthenticationCheck.Valid;

        var stored = await proofs.FindAsync(hash, ct);
        var reason = stored is null
            ? ReauthenticationRejection.Unknown
            : stored.RejectionFor(userId, sessionId, purpose, targetId, now)
              // Accepted by the rules but not updated: another consumption took it between both statements.
              ?? ReauthenticationRejection.Consumed;
        await audit.RecordAsync(new AuditRecord(now, AuditPrincipal.User(principal.UserId), IdentityAuditActions.ReauthenticationProofRejected,
            AuditOutcome.Denied, null, principal.UserId, new Dictionary<string, string>
            {
                ["purpose"] = purpose,
                ["targetId"] = targetId.ToString(),
                ["reason"] = Name(reason),
            }, null), ct);
        return ReauthenticationCheck.Invalid(Failure(reason));
    }

    private static string Name(ReauthenticationRejection reason) => reason switch
    {
        ReauthenticationRejection.Expired => "expired",
        ReauthenticationRejection.Consumed => "consumed",
        ReauthenticationRejection.OtherSession => "other_session",
        ReauthenticationRejection.OtherTarget => "other_target",
        _ => "unknown",
    };

    private static ReauthenticationFailure Failure(ReauthenticationRejection reason) => reason switch
    {
        ReauthenticationRejection.Expired => ReauthenticationFailure.Expired,
        ReauthenticationRejection.Consumed => ReauthenticationFailure.Consumed,
        ReauthenticationRejection.OtherSession => ReauthenticationFailure.OtherSession,
        ReauthenticationRejection.OtherTarget => ReauthenticationFailure.OtherTarget,
        _ => ReauthenticationFailure.Unknown,
    };
}
