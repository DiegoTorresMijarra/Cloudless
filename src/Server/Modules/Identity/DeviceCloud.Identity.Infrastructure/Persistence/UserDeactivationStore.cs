using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Identity.Infrastructure.Persistence;

/// <summary>
/// The module transaction of a deactivation (identity.md 6.9): the user (with optimistic concurrency) and the revocation of their
/// Devices and Tokens and the invalidation of their pending Invitations and Device link codes commit together or not at all.
/// </summary>
internal sealed class UserDeactivationStore(IdentityDbContext db) : IUserDeactivationStore
{
    public async Task<UserDeactivationOutcome> SaveDeactivationAsync(User deactivated, CancellationToken ct)
    {
        if (deactivated is not { Status: UserStatus.Deactivated, DeactivatedAt: { } at, DeactivatedByUserId: { } by })
            throw new InvalidOperationException("Only a user already deactivated by the domain can be saved as a deactivation.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // First the user: a lost race aborts before anything else is touched (the transaction is rolled back on dispose).
        await PersistenceErrors.SaveUpdateAsync(db, deactivated, ct);

        var devices = await db.Devices.Where(d => d.UserId == deactivated.Id && d.RevokedAt == null).Select(d => d.Id).ToListAsync(ct);
        if (devices.Count > 0)
            await db.Devices.Where(d => devices.Contains(d.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.RevokedAt, at).SetProperty(d => d.RevokedByUserId, by), ct);

        var tokens = await db.Tokens.Where(t => t.OwnerUserId == deactivated.Id && t.RevokedAt == null).Select(t => t.Id).ToListAsync(ct);
        if (tokens.Count > 0)
            await db.Tokens.Where(t => tokens.Contains(t.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, at).SetProperty(t => t.RevokedByUserId, by), ct);

        var clientGrants = await db.ClientGrants.Where(g => g.UserId == deactivated.Id && g.RevokedAt == null).Select(g => g.Id).ToListAsync(ct);
        if (clientGrants.Count > 0)
            await db.ClientGrants.Where(g => clientGrants.Contains(g.Id))
                // The deactivation is what gets audited: a later revocation of one of these grants has nothing to replay.
                .ExecuteUpdateAsync(s => s.SetProperty(g => g.RevokedAt, at).SetProperty(g => g.RevokedByUserId, by)
                    .SetProperty(g => g.RevocationAuditedAt, at), ct);

        await db.Invitations.Where(i => i.UserId == deactivated.Id && i.ConsumedAt == null && i.InvalidatedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.InvalidatedAt, at), ct);
        await db.DeviceLinkCodes.Where(c => c.UserId == deactivated.Id && c.RedeemedAt == null && c.InvalidatedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.InvalidatedAt, at), ct);

        await tx.CommitAsync(ct);
        return new UserDeactivationOutcome(devices, tokens) { RevokedGrants = clientGrants };
    }
}
