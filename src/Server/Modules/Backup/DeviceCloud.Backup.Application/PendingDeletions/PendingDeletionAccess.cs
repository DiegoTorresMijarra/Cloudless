using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.PendingDeletions;

internal static class PendingDeletionAccess
{
    /// <summary>The PendingDeletion when the principal is its owner in a PWA session (ADR-0007); anyone else (admins included) gets <c>pending_deletion_not_found</c>, audited.</summary>
    public static async Task<(PendingDeletion? Value, string? Code)> FindAsync(JobSupport support, IPendingDeletionRepository repository, CurrentPrincipal principal,
        Guid id, string operation, string? sourceAddress, CancellationToken ct)
    {
        if (principal.Type != PrincipalType.User || principal.SessionKind != SessionKind.Pwa) return (null, JobErrorCodes.InteractiveSessionRequired);
        var value = await repository.GetAsync(new PendingDeletionId(id), ct);
        if (value is null) return (null, JobErrorCodes.PendingDeletionNotFound);
        if (value.UserId.Value == principal.UserId) return (value, null);
        await support.DeniedAsync(principal, operation, JobErrorCodes.PendingDeletionNotFound, null, id, sourceAddress, ct);
        return (null, JobErrorCodes.PendingDeletionNotFound);
    }

    public static PendingDeletionSummary Summary(PendingDeletion p) =>
        new(p.Id.Value, p.State.ToString().ToLowerInvariant(), p.FileCount, p.CreatedAt, p.ExpiresAt, p.DecidedAt);
}
