using IdentityErrorCodes = DeviceCloud.Identity.Contracts.IdentityErrorCodes;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DeviceCloud.Identity.Infrastructure.Persistence;

internal static class PersistenceErrors
{
    public static bool IsUniqueViolation(DbUpdateException e, string? constraint = null) =>
        e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg
        && (constraint is null || pg.ConstraintName == constraint);

    /// <summary>Saves a tracked, already read aggregate; maps a lost optimistic-concurrency race to the port exception.</summary>
    public static async Task SaveUpdateAsync(DbContext db, object aggregate, CancellationToken ct)
    {
        if (db.Entry(aggregate).State == EntityState.Detached)
            throw new InvalidOperationException(
                $"{aggregate.GetType().Name} was not read through this repository scope, so its RowVersion is unknown.");
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException e)
        {
            throw new IdentityConcurrencyException(
                $"The {aggregate.GetType().Name} was modified by another request since it was read.", e);
        }
    }

    public static void Detach(DbContext db, params object[] entities)
    {
        foreach (var e in entities) db.Entry(e).State = EntityState.Detached;
    }
}

internal sealed class UserRepository(IdentityDbContext db) : IUserRepository
{
    public Task<User?> GetAsync(UserId id, CancellationToken ct) =>
        db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);

    public Task<User?> GetUntrackedAsync(UserId id, CancellationToken ct) =>
        db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct);

    public Task<User?> FindByUserNameAsync(NormalizedUserName name, CancellationToken ct) =>
        db.Users.FirstOrDefaultAsync(u => u.NormalizedUserName == name, ct);

    public async Task<IReadOnlyList<User>> ListAsync(UserQuery query, CancellationToken ct)
    {
        IQueryable<User> users = db.Users;
        if (query.Role is { } role) users = users.Where(u => u.Role == role);
        if (query.Status is { } status) users = users.Where(u => u.Status == status);
        if (query.CreatedBy is { } createdBy) users = users.Where(u => u.CreatedByUserId == createdBy);
        var ordered = users.OrderBy(u => u.NormalizedUserName);
        if (query.Search is not { Length: > 0 } search)
            return await ordered.Skip(query.Skip).Take(query.Take).ToListAsync(ct);

        // The names are value objects with converters, which PostgreSQL cannot search; a household has few users, so filter in memory.
        var all = await ordered.ToListAsync(ct);
        return all.Where(u => u.UserName.Value.Contains(search, StringComparison.OrdinalIgnoreCase)
                              || u.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase))
            .Skip(query.Skip).Take(query.Take).ToList();
    }

    public Task<int> CountActiveByRoleAsync(GlobalRole role, CancellationToken ct) =>
        db.Users.CountAsync(u => u.Role == role && u.Status == UserStatus.Active, ct);

    public Task AddAsync(User user, CancellationToken ct) => AddCoreAsync(user, null, ct);

    public Task AddAsync(User user, UserCredential password, CancellationToken ct) => AddCoreAsync(user, password, ct);

    private async Task AddCoreAsync(User user, UserCredential? password, CancellationToken ct)
    {
        db.Users.Add(user);
        if (password is not null) db.UserCredentials.Add(password);
        try
        {
            await db.SaveChangesAsync(ct); // one transaction
        }
        catch (DbUpdateException e) when (PersistenceErrors.IsUniqueViolation(e, IdentityDbContext.UserNameIndex))
        {
            PersistenceErrors.Detach(db, password is null ? [user] : [user, password]);
            throw new IdentityDomainException(IdentityErrorCodes.UsernameTaken);
        }
    }

    public Task UpdateAsync(User user, CancellationToken ct) => PersistenceErrors.SaveUpdateAsync(db, user, ct);

    public async Task<UserCredential?> GetPasswordCredentialAsync(UserId userId, CancellationToken ct)
    {
        // One already tracked by this scope is reread, not returned as it was: the caller asks what is stored now.
        if (db.ChangeTracker.Entries<UserCredential>().FirstOrDefault(e => e.Entity.UserId == userId && e.Entity.Kind == CredentialKind.Password)
            is { State: EntityState.Unchanged } tracked)
            await tracked.ReloadAsync(ct);
        return await db.UserCredentials.FirstOrDefaultAsync(c => c.UserId == userId && c.Kind == CredentialKind.Password, ct);
    }

    public async Task<bool> TryReplacePasswordSecretAsync(UserCredential credential, string expectedSecret, CancellationToken ct)
    {
        var updated = await db.UserCredentials
            .Where(c => c.Id == credential.Id && c.Secret == expectedSecret)
            .ExecuteUpdateAsync(s => s
                .SetProperty(c => c.Secret, credential.Secret)
                .SetProperty(c => c.LastUsedAt, credential.LastUsedAt)
                .SetProperty(c => c.ChangedAt, credential.ChangedAt), ct);
        db.Entry(credential).State = EntityState.Detached;
        return updated == 1;
    }

    public async Task SavePasswordCredentialAsync(UserCredential credential, CancellationToken ct)
    {
        if (db.Entry(credential).State == EntityState.Detached) db.UserCredentials.Add(credential);
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// The lockout counter as single-statement updates (identity.md 2.3): PostgreSQL locks the row, so concurrent failures queue and each
/// one sees the count of the previous one. The rule mirrors <see cref="User.RegisterFailedLogin"/>.
/// </summary>
internal sealed class UserLockoutStore(IdentityDbContext db) : IUserLockoutStore
{
    public async Task<FailedLoginOutcome> RegisterFailedLoginAsync(UserId id, DateTimeOffset now, TimeSpan lockoutDuration, CancellationToken ct)
    {
        if (lockoutDuration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(lockoutDuration));
        var until = now + lockoutDuration;
        // The table is identity.users (IdentityDbContext.Schema); the SET expressions read the values before the update.
        var lockedNow = await db.Database.SqlQuery<bool>($"""
            UPDATE identity.users SET
                "FailedLoginCount" = CASE WHEN "FailedLoginCount" + 1 >= {User.LockoutThreshold} THEN 0 ELSE "FailedLoginCount" + 1 END,
                "LockoutEndsAt" = CASE WHEN "FailedLoginCount" + 1 >= {User.LockoutThreshold} THEN {until} ELSE NULL END
            WHERE "Id" = {id.Value} AND ("LockoutEndsAt" IS NULL OR "LockoutEndsAt" <= {now})
            RETURNING "LockoutEndsAt" IS NOT NULL AS "Value"
            """).ToListAsync(ct);
        await RefreshTrackedAsync(id, ct);
        return lockedNow switch
        {
            [] => FailedLoginOutcome.NotCounted,
            [true] => FailedLoginOutcome.LockedNow,
            _ => FailedLoginOutcome.Counted,
        };
    }

    public async Task<bool> TryRegisterSuccessfulLoginAsync(UserId id, string expectedSecret, DateTimeOffset now, CancellationToken ct)
    {
        var updated = await db.Users
            .Where(u => u.Id == id && u.Status == UserStatus.Active && (u.LockoutEndsAt == null || u.LockoutEndsAt <= now)
                && db.UserCredentials.Any(c => c.UserId == u.Id && c.Kind == CredentialKind.Password && c.Secret == expectedSecret))
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.FailedLoginCount, 0).SetProperty(u => u.LockoutEndsAt, (DateTimeOffset?)null), ct);
        await RefreshTrackedAsync(id, ct);
        return updated == 1;
    }

    public async Task UnlockAsync(UserId id, CancellationToken ct)
    {
        await db.Users.Where(u => u.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.FailedLoginCount, 0).SetProperty(u => u.LockoutEndsAt, (DateTimeOffset?)null), ct);
        await RefreshTrackedAsync(id, ct);
    }

    /// <summary>A user read by the same scope gets the new values and RowVersion, so a later <see cref="IUserRepository.UpdateAsync"/> does not conflict.</summary>
    private async Task RefreshTrackedAsync(UserId id, CancellationToken ct)
    {
        if (db.ChangeTracker.Entries<User>().FirstOrDefault(e => e.Entity.Id == id) is { } entry)
            await entry.ReloadAsync(ct);
    }
}

internal sealed class InstallationRepository(IdentityDbContext db) : IInstallationRepository
{
    public Task<bool> IsCompletedAsync(CancellationToken ct) => db.Installation.AnyAsync(ct);

    public async Task<bool> TryCompleteAsync(User superadmin, UserCredential password, CancellationToken ct)
    {
        if (await IsCompletedAsync(ct)) return false;

        var installation = Installation.Complete(superadmin.Id, superadmin.CreatedAt);
        db.Users.Add(superadmin);
        db.UserCredentials.Add(password);
        db.Installation.Add(installation);
        try
        {
            await db.SaveChangesAsync(ct); // user, credential and the single Installation row: one transaction
            return true;
        }
        catch (DbUpdateException e) when (PersistenceErrors.IsUniqueViolation(e))
        {
            PersistenceErrors.Detach(db, superadmin, password, installation);
            // The loser of the race may fail on the Installation key or, if it inserted the user first, on the user name.
            if (await IsCompletedAsync(ct)) return false;
            if (PersistenceErrors.IsUniqueViolation(e, IdentityDbContext.UserNameIndex))
                throw new IdentityDomainException(IdentityErrorCodes.UsernameTaken);
            throw;
        }
    }
}

internal sealed class InvitationRepository(IdentityDbContext db, TimeProvider clock) : IInvitationRepository
{
    public Task<Invitation?> FindActiveByTokenHashAsync(SecretHash hash, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return db.Invitations.FirstOrDefaultAsync(
            i => i.TokenHash == hash && i.ConsumedAt == null && i.InvalidatedAt == null && i.ExpiresAt > now, ct);
    }

    public async Task AddAsync(Invitation invitation, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Invitations
            .Where(i => i.UserId == invitation.UserId && i.Purpose == invitation.Purpose
                        && i.ConsumedAt == null && i.InvalidatedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.InvalidatedAt, invitation.CreatedAt), ct);
        db.Invitations.Add(invitation);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task<bool> TryConsumeAsync(InvitationId id, DateTimeOffset at, PasswordResetNotice? notice, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var consumed = await db.Invitations
            .Where(i => i.Id == id && i.ConsumedAt == null && i.InvalidatedAt == null && i.ExpiresAt > at)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.ConsumedAt, at), ct) == 1;
        if (consumed && notice is not null)
        {
            db.PasswordResetNotices.Add(notice);
            await db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);
        return consumed;
    }
}

internal sealed class DeviceRepository(IdentityDbContext db) : IDeviceRepository, IDeviceDirectory
{
    public Task<Device?> GetAsync(DeviceId id, CancellationToken ct) =>
        db.Devices.FirstOrDefaultAsync(d => d.Id == id, ct);

    public async Task<IReadOnlyList<Device>> ListByUserAsync(UserId userId, bool includeRevoked, CancellationToken ct)
    {
        var devices = db.Devices.Where(d => d.UserId == userId);
        if (!includeRevoked) devices = devices.Where(d => d.RevokedAt == null);
        return await devices.OrderBy(d => d.LinkedAt).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<Device>> ListAllAsync(int skip, int take, CancellationToken ct) =>
        await db.Devices.OrderBy(d => d.LinkedAt).ThenBy(d => d.Id).Skip(skip).Take(take).ToListAsync(ct);

    public async Task<IReadOnlyList<Device>> ListNotRevokedAsync(int skip, int take, CancellationToken ct) =>
        await db.Devices.Where(d => d.RevokedAt == null).OrderBy(d => d.LinkedAt).ThenBy(d => d.Id).Skip(skip).Take(take).ToListAsync(ct);

    public async Task AddAsync(Device device, CancellationToken ct)
    {
        db.Devices.Add(device);
        await db.SaveChangesAsync(ct);
    }

    public Task UpdateAsync(Device device, CancellationToken ct) => PersistenceErrors.SaveUpdateAsync(db, device, ct);

    public async Task<bool> TrySetCredentialAsync(DeviceId id, SessionId session, CancellationToken ct) =>
        await db.Devices.Where(d => d.Id == id && d.CredentialId == null && d.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.CredentialId, session), ct) == 1;

    public async Task<bool> TryRelinkAsync(DeviceId id, SessionId session, DateTimeOffset at, CancellationToken ct) =>
        await db.Devices.Where(d => d.Id == id && d.CredentialId == null && d.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.CredentialId, session).SetProperty(d => d.RelinkedAt, at), ct) == 1;

    public async Task<bool> TryClearCredentialAsync(DeviceId id, SessionId session, CancellationToken ct) =>
        await db.Devices.Where(d => d.Id == id && d.CredentialId == session && d.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.CredentialId, (SessionId?)null), ct) == 1;

    public async Task<bool> TryTouchLastSeenAsync(DeviceId id, DateTimeOffset at, CancellationToken ct)
    {
        var threshold = at - Device.LastSeenResolution;
        return await db.Devices.Where(d => d.Id == id && (d.LastSeenAt == null || d.LastSeenAt <= threshold))
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.LastSeenAt, at), ct) == 1;
    }
}

internal sealed class DeviceLinkCodeRepository(IdentityDbContext db) : IDeviceLinkCodeRepository
{
    public async Task AddAsync(DeviceLinkCode code, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.DeviceLinkCodes
            .Where(c => c.UserId == code.UserId && c.RedeemedAt == null && c.InvalidatedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.InvalidatedAt, code.CreatedAt), ct);
        db.DeviceLinkCodes.Add(code);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public Task<DeviceLinkCode?> FindActiveAsync(SecretHash hash, DateTimeOffset at, CancellationToken ct) =>
        db.DeviceLinkCodes.AsNoTracking().FirstOrDefaultAsync(
            c => c.CodeHash == hash && c.RedeemedAt == null && c.InvalidatedAt == null && c.ExpiresAt > at, ct);

    public async Task<DeviceLinkCode?> TryRedeemAsync(SecretHash hash, DateTimeOffset at, DeviceId deviceId, CancellationToken ct)
    {
        var updated = await db.DeviceLinkCodes
            .Where(c => c.CodeHash == hash && c.RedeemedAt == null && c.InvalidatedAt == null && c.ExpiresAt > at
                        && (c.TargetDeviceId == null || c.TargetDeviceId == deviceId))
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.RedeemedAt, at).SetProperty(c => c.RedeemedDeviceId, deviceId), ct);
        if (updated != 1) return null;
        return await db.DeviceLinkCodes.AsNoTracking().FirstAsync(c => c.CodeHash == hash, ct);
    }

    public async Task InvalidateActiveForDeviceAsync(DeviceId deviceId, DateTimeOffset at, CancellationToken ct) =>
        await db.DeviceLinkCodes
            .Where(c => c.TargetDeviceId == deviceId && c.RedeemedAt == null && c.InvalidatedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.InvalidatedAt, at), ct);
}

internal sealed class TokenStore(IdentityDbContext db) : ITokenStore
{
    public async Task AddAsync(Token token, CancellationToken ct)
    {
        db.Tokens.Add(token);
        await db.SaveChangesAsync(ct);
    }

    public Task<Token?> FindByPrefixAsync(TokenPrefix prefix, CancellationToken ct) =>
        db.Tokens.FirstOrDefaultAsync(t => t.Prefix == prefix, ct);

    public Task<Token?> FindByIdAsync(TokenId id, CancellationToken ct) =>
        db.Tokens.FirstOrDefaultAsync(t => t.Id == id, ct);

    public async Task<IReadOnlyList<Token>> ListAsync(TokenQuery query, CancellationToken ct)
    {
        IQueryable<Token> tokens = db.Tokens;
        if (query.Owner is { } owner) tokens = tokens.Where(t => t.OwnerUserId == owner);
        if (!query.IncludeRevoked) tokens = tokens.Where(t => t.RevokedAt == null);
        return await tokens.OrderByDescending(t => t.CreatedAt).Skip(query.Skip).Take(query.Take).ToListAsync(ct);
    }

    public Task UpdateAsync(Token token, CancellationToken ct) => PersistenceErrors.SaveUpdateAsync(db, token, ct);

    public async Task<int> RevokeAllByOwnerAsync(UserId owner, DateTimeOffset at, UserId revokedBy, CancellationToken ct) =>
        await db.Tokens.Where(t => t.OwnerUserId == owner && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, at).SetProperty(t => t.RevokedByUserId, revokedBy), ct);
}

internal sealed class PasswordResetNoticeRepository(IdentityDbContext db) : IPasswordResetNoticeRepository
{
    public Task<PasswordResetNotice?> FindAsync(PasswordResetNoticeId id, CancellationToken ct) =>
        db.PasswordResetNotices.AsNoTracking().FirstOrDefaultAsync(n => n.Id == id, ct);

    public async Task<IReadOnlyList<PasswordResetNotice>> ListUnacknowledgedAsync(UserId userId, CancellationToken ct) =>
        await db.PasswordResetNotices.AsNoTracking().Where(n => n.UserId == userId && n.AcknowledgedAt == null)
            .OrderByDescending(n => n.AcceptedAt).ThenByDescending(n => n.Id).ToListAsync(ct);

    public async Task<IReadOnlyList<PasswordResetNotice>> ListRecentAsync(UserId userId, DateTimeOffset since, int limit, CancellationToken ct) =>
        await db.PasswordResetNotices.AsNoTracking().Where(n => n.UserId == userId && n.AcceptedAt >= since)
            .OrderByDescending(n => n.AcceptedAt).ThenByDescending(n => n.Id).Take(limit).ToListAsync(ct);

    public async Task<bool> TryAcknowledgeAsync(PasswordResetNoticeId id, DateTimeOffset at, SessionId? session, CancellationToken ct) =>
        await db.PasswordResetNotices.Where(n => n.Id == id && n.AcknowledgedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.AcknowledgedAt, at).SetProperty(n => n.AcknowledgedSessionId, session), ct) == 1;
}

public sealed class ReauthenticationProofRepository(IdentityDbContext db) : IReauthenticationProofRepository
{
    public async Task AddAsync(ReauthenticationProof proof, CancellationToken ct)
    {
        db.ReauthenticationProofs.Add(proof);
        await db.SaveChangesAsync(ct);
    }

    // One UPDATE with every condition: two concurrent consumptions cannot both match the unconsumed row.
    public async Task<bool> TryConsumeAsync(SecretHash hash, UserId userId, SessionId sessionId, string purpose, Guid targetId, DateTimeOffset now,
        CancellationToken ct) =>
        await db.ReauthenticationProofs
            .Where(p => p.ProofHash == hash && p.UserId == userId && p.SessionId == sessionId && p.Purpose == purpose && p.TargetId == targetId
                && p.ConsumedAt == null && p.ExpiresAt > now)
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.ConsumedAt, now), ct) == 1;

    public Task<ReauthenticationProof?> FindAsync(SecretHash hash, CancellationToken ct) =>
        db.ReauthenticationProofs.AsNoTracking().SingleOrDefaultAsync(p => p.ProofHash == hash, ct);

    public Task<int> DeleteSpentAsync(DateTimeOffset before, int limit, CancellationToken ct) =>
        db.ReauthenticationProofs
            .Where(p => p.ExpiresAt < before || p.ConsumedAt < before)
            .OrderBy(p => p.ExpiresAt)
            .Take(limit)
            .ExecuteDeleteAsync(ct);
}

internal sealed class ClientGrantRepository(IdentityDbContext db) : IClientGrantRepository
{
    public Task<ClientGrant?> GetAsync(ClientGrantId id, CancellationToken ct) =>
        db.ClientGrants.AsNoTracking().SingleOrDefaultAsync(g => g.Id == id, ct);

    public Task<ClientGrant?> GetActiveAsync(UserId userId, string clientId, CancellationToken ct) =>
        db.ClientGrants.AsNoTracking().SingleOrDefaultAsync(g => g.UserId == userId && g.ClientId == clientId && g.RevokedAt == null, ct);

    public async Task<IReadOnlyList<ClientGrant>> ListActiveByUserAsync(UserId userId, CancellationToken ct) =>
        await db.ClientGrants.AsNoTracking().Where(g => g.UserId == userId && g.RevokedAt == null).OrderBy(g => g.Id).ToListAsync(ct);

    public async Task<IReadOnlyList<ClientGrant>> ListToRevokeByClientAsync(string clientId, CancellationToken ct) =>
        await db.ClientGrants.AsNoTracking().Where(g => g.ClientId == clientId && (g.RevokedAt == null || g.RevocationAuditedAt == null)).OrderBy(g => g.Id).ToListAsync(ct);

    public async Task<bool> AddAsync(ClientGrant grant, CancellationToken ct)
    {
        db.ClientGrants.Add(grant);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException e) when (PersistenceErrors.IsUniqueViolation(e, "ux_client_grants_live"))
        {
            return false;
        }
        finally
        {
            PersistenceErrors.Detach(db, grant);
        }
    }

    public async Task<bool> UpdateIfVersionAsync(ClientGrant grant, int expectedVersion, CancellationToken ct)
    {
        var entry = db.ClientGrants.Update(grant);
        entry.Property(g => g.Version).OriginalValue = expectedVersion;
        // Revocation does not move the version: these columns must never be written back from a stale read.
        entry.Property(g => g.RevokedAt).IsModified = false;
        entry.Property(g => g.RevokedByUserId).IsModified = false;
        entry.Property(g => g.RevocationAuditedAt).IsModified = false;
        entry.Property(g => g.LastUsedAt).IsModified = false;
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.SaveChangesAsync(ct);
            // The row is now locked by the update: a concurrent revocation is either visible here or waits for the commit.
            if (await db.ClientGrants.AsNoTracking().AnyAsync(g => g.Id == grant.Id && g.RevokedAt != null, ct))
                return false;
            await tx.CommitAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
        finally
        {
            PersistenceErrors.Detach(db, grant);
        }
    }

    public async Task<bool> RevokeAsync(ClientGrantId id, UserId by, DateTimeOffset now, CancellationToken ct) =>
        await db.ClientGrants.Where(g => g.Id == id && g.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(g => g.RevokedAt, now).SetProperty(g => g.RevokedByUserId, by), ct) == 1;

    public Task MarkRevocationAuditedAsync(ClientGrantId id, DateTimeOffset now, CancellationToken ct) =>
        db.ClientGrants.Where(g => g.Id == id).ExecuteUpdateAsync(s => s.SetProperty(g => g.RevocationAuditedAt, now), ct);

    public async Task TouchLastUsedAsync(ClientGrantId id, DateTimeOffset now, CancellationToken ct)
    {
        var threshold = now - TimeSpan.FromMinutes(1);
        await db.ClientGrants.Where(g => g.Id == id && (g.LastUsedAt == null || g.LastUsedAt <= threshold))
            .ExecuteUpdateAsync(s => s.SetProperty(g => g.LastUsedAt, now), ct);
    }
}
