using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Spaces;

/// <summary>
/// Keeps <c>OwnerInactiveSince</c> in line with the state of each owner (issue 0067, storage.md 6.11). Nothing is deleted or blocked: the mark
/// only tells the admin which Spaces need a decision. Every operation is idempotent and re-reads the user, so a stale or duplicated event
/// cannot leave a wrong mark; <see cref="ReconcileAsync"/> repairs lost events.
/// </summary>
public sealed class OwnerInactivity(
    ISpaceRepository spaces,
    IStorageUnitOfWork unitOfWork,
    IIdentityQueries identity,
    IAuditLog audit,
    TimeProvider time)
{
    private const int PageSize = 100;
    private const int Attempts = 3;

    /// <summary>Marks every Space of the user if the user is (still) deactivated. Returns how many Spaces changed.</summary>
    public async Task<int> MarkAsync(Guid userId, CancellationToken ct)
    {
        var user = await identity.GetUserSummaryAsync(userId, ct);
        return user is { Status: IdentityUserStatus.Deactivated } ? await SyncAsync(userId, true, ct) : 0;
    }

    /// <summary>Clears the marks of the user and makes sure their personal Space exists, if the user is (still) not deactivated.</summary>
    public async Task<int> ClearAsync(Guid userId, PersonalSpaces personalSpaces, CancellationToken ct)
    {
        var user = await identity.GetUserSummaryAsync(userId, ct);
        if (user is null or { Status: IdentityUserStatus.Deactivated })
            return 0;
        var cleared = await SyncAsync(userId, false, ct);
        await personalSpaces.EnsureAsync(userId, ct);
        return cleared;
    }

    /// <summary>Corrects the marks of every owner according to their current state. Returns how many Spaces changed.</summary>
    public async Task<int> ReconcileAsync(CancellationToken ct)
    {
        var changed = 0;
        for (var skip = 0; ; skip += PageSize)
        {
            var page = await identity.ListUsersAsync(new IdentityUserFilter(Skip: skip, Take: PageSize), ct);
            foreach (var listed in page)
            {
                // The listing may be stale: decide with the current state.
                var fresh = await identity.GetUserSummaryAsync(listed.Id, ct);
                if (fresh is not null)
                    changed += await SyncAsync(fresh.Id, fresh.Status == IdentityUserStatus.Deactivated, ct);
            }
            if (page.Count < PageSize)
                return changed;
        }
    }

    private async Task<int> SyncAsync(Guid userId, bool inactive, CancellationToken ct)
    {
        var changed = 0;
        foreach (var listed in await spaces.ListAsync(new SpaceQuery(Owner: new UserId(userId), OwnerInactive: !inactive), ct))
            if (await SetMarkAsync(listed.Id, userId, inactive, ct))
                changed++;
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
public sealed class UserReactivatedHandler(OwnerInactivity inactivity, PersonalSpaces personalSpaces) : IIdentityEventHandler<UserReactivated>
{
    public async Task HandleAsync(UserReactivated @event, CancellationToken ct) => await inactivity.ClearAsync(@event.UserId, personalSpaces, ct);
}
