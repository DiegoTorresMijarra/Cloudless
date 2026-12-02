using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Spaces;

/// <summary>
/// Keeps <c>OwnerInactiveSince</c> in line with the state of each owner (issue 0067, storage.md 6.11). Nothing is deleted or blocked: the mark
/// only tells the admin which Spaces need a decision. Every operation is idempotent and decides with the state it reads from Identity, not
/// with the event: after synchronizing it reads the state again and, if it changed meanwhile (a deactivation and a reactivation that cross),
/// it synchronizes the other way, up to <c>MaxRounds</c> times. A Space that fails is audited as <c>Failed</c> and does not stop the others;
/// <see cref="ReconcileAsync"/> (at start) repairs whatever is left.
/// </summary>
public sealed class OwnerInactivity(
    ISpaceRepository spaces,
    IStorageUnitOfWork unitOfWork,
    IIdentityQueries identity,
    PersonalSpaces personalSpaces,
    IAuditLog audit,
    TimeProvider time)
{
    private const int PageSize = 100;
    private const int Attempts = 3;
    private const int MaxRounds = 3;

    /// <summary>Synchronizes the marks of the user with their current state (a deactivated user gets them). Returns how many Spaces changed.</summary>
    public Task<int> MarkAsync(Guid userId, CancellationToken ct) => SettleAsync(userId, ct);

    /// <summary>
    /// Synchronizes the marks and, if the user is not deactivated, ensures their personal Space even if a mark could not be updated.
    /// </summary>
    public async Task<int> ClearAsync(Guid userId, CancellationToken ct)
    {
        try
        {
            return await SettleAsync(userId, ct);
        }
        finally
        {
            var user = await identity.GetUserSummaryAsync(userId, ct);
            if (user is not null and not { Status: IdentityUserStatus.Deactivated })
                await personalSpaces.EnsureAsync(userId, ct);
        }
    }

    /// <summary>Corrects the marks of every owner according to their current state. Returns how many Spaces changed.</summary>
    public async Task<int> ReconcileAsync(CancellationToken ct)
    {
        var changed = 0;
        for (var skip = 0; ; skip += PageSize)
        {
            var page = await identity.ListUsersAsync(new IdentityUserFilter(Skip: skip, Take: PageSize), ct);
            foreach (var listed in page)
                changed += await SettleAsync(listed.Id, ct); // the listing may be stale: SettleAsync reads the current state
            if (page.Count < PageSize)
                return changed;
        }
    }

    private async Task<int> SettleAsync(Guid userId, CancellationToken ct)
    {
        var changed = 0;
        for (var round = 0; round < MaxRounds; round++)
        {
            var user = await identity.GetUserSummaryAsync(userId, ct);
            if (user is null)
                return changed;
            var inactive = user.Status == IdentityUserStatus.Deactivated;
            changed += await SyncAsync(userId, inactive, ct);
            var after = await identity.GetUserSummaryAsync(userId, ct);
            if (after is null || (after.Status == IdentityUserStatus.Deactivated) == inactive)
                return changed;
        }
        return changed;
    }

    private async Task<int> SyncAsync(Guid userId, bool inactive, CancellationToken ct)
    {
        var changed = 0;
        foreach (var listed in await spaces.ListAsync(new SpaceQuery(Owner: new UserId(userId), OwnerInactive: !inactive), ct))
        {
            try
            {
                if (await SetMarkAsync(listed.Id, userId, inactive, ct))
                    changed++;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.System, StorageAuditActions.SpaceOwnerInactive, AuditOutcome.Failed,
                    listed.RootNodeId.Value, listed.Id.Value,
                    new Dictionary<string, string> { ["owner"] = userId.ToString(), ["state"] = inactive ? "marked" : "cleared", ["error"] = e.GetType().Name }, null), ct);
            }
        }
        return changed;
    }

    private async Task<bool> SetMarkAsync(SpaceId id, Guid userId, bool inactive, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            // Read again so the update checks the version this writer saw (the listing does not track it).
            var space = await spaces.GetAsync(id, ct);
            if (space is null || space.OwnerUserId.Value != userId)
                return false; // deleted or reassigned meanwhile
            var now = time.GetUtcNow();
            if (!(inactive ? space.MarkOwnerInactive(now) : space.ClearOwnerInactive(now)))
                return false;
            try
            {
                await unitOfWork.ExecuteAsync<int>(async token =>
                {
                    await spaces.UpdateAsync(space, token);
                    return 0;
                }, ct);
            }
            catch (StorageConcurrencyException) when (attempt < Attempts)
            {
                continue; // someone else changed the Space; evaluate it again
            }
            await audit.RecordAsync(new AuditRecord(now, AuditPrincipal.System, StorageAuditActions.SpaceOwnerInactive, AuditOutcome.Succeeded,
                space.RootNodeId.Value, space.Id.Value,
                new Dictionary<string, string> { ["owner"] = userId.ToString(), ["state"] = inactive ? "marked" : "cleared", ["name"] = space.Name.Value }, null), ct);
            return true;
        }
    }
}

/// <summary>Marks the Spaces of a deactivated user. Idempotent.</summary>
public sealed class UserDeactivatedHandler(OwnerInactivity inactivity) : IIdentityEventHandler<UserDeactivated>
{
    public async Task HandleAsync(UserDeactivated @event, CancellationToken ct) => await inactivity.MarkAsync(@event.UserId, ct);
}

/// <summary>Clears the marks of a reactivated user and ensures their personal Space right away. Idempotent.</summary>
public sealed class UserReactivatedHandler(OwnerInactivity inactivity) : IIdentityEventHandler<UserReactivated>
{
    public async Task HandleAsync(UserReactivated @event, CancellationToken ct) => await inactivity.ClearAsync(@event.UserId, ct);
}
