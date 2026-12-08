using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Spaces;

/// <summary>
/// Hands every Space of a deactivated user to an Active one (issue 0069, storage.md 6.11). One transaction: each Space is read with its lock
/// (so the write checks the version it saw), moved and, if personal, turned shared. Versions keep their author and no counter moves: the
/// quota of a user counts what that user uploaded. Audit and <see cref="SpaceOwnerChanged"/> come after the commit.
/// </summary>
/// <remarks>
/// Permissions (decision local, 0069; replaced by issue 0081): <see cref="StorageAdministrationGate"/> over the origin and over the
/// target, so an admin cannot take or hand Spaces to another admin or a superadmin. Session and role are checked first, so a caller that may not
/// manage users learns nothing about them; every denial is audited as <c>storage.access.denied</c>.
/// </remarks>
public sealed class ReassignUserSpaces(
    ISpaceRepository spaces,
    IStorageUnitOfWork unitOfWork,
    IIdentityQueries identity,
    StorageAdministrationGate gate,
    IAdministrationScope scope,
    PersonalSpaces personalSpaces,
    IAuditLog audit,
    IStorageEventPublisher events,
    TimeProvider time)
{
    public const string UserNotFound = "user_not_found";
    public const string UserNotDeactivated = "user_not_deactivated";
    public const string TargetNotActive = "target_not_active";
    public const string SameUser = "same_user";
    public const string InvalidTarget = "invalid_target";
    public const string CannotTakeOwnership = "cannot_take_ownership";
    public const string OwnerChangeRequiresSuperadmin = "owner_change_requires_superadmin";

    /// <returns>The ids of the Spaces that changed owner, in the order of their names.</returns>
    public async Task<IReadOnlyList<Guid>> ReassignAsync(CurrentPrincipal principal, Guid fromUserId, Guid toUserId, string? sourceAddress, CancellationToken ct)
    {
        // Session and role first: nothing about the users leaks to who cannot manage any.
        await DenyUnlessAsync(gate.ForRole(principal), principal, fromUserId, sourceAddress, ct);
        if (toUserId == Guid.Empty)
            throw new SpaceException(InvalidTarget, "The target user is required.");
        // Scope over the origin (issue 0081): for an admin an unknown user is as unmanageable as an unassigned one, so nothing can be enumerated.
        await DenyUnlessAsync(await gate.ForUserAsync(principal, fromUserId, ct), principal, fromUserId, sourceAddress, ct);
        var from = await identity.GetUserSummaryAsync(fromUserId, ct) ?? throw new SpaceException(UserNotFound, "The user does not exist.");
        if (principal.Role != GlobalRole.Superadmin)
            await DenyDestinationAsync(principal, toUserId, sourceAddress, ct);
        if (from.Status != IdentityUserStatus.Deactivated)
            throw new SpaceException(UserNotDeactivated, "The user is not deactivated.");
        if (toUserId == fromUserId)
            throw new SpaceException(SameUser, "The target is the same user.");
        var to = await identity.GetUserSummaryAsync(toUserId, ct) ?? throw new SpaceException(UserNotFound, "The target does not exist.");
        if (to.Status != IdentityUserStatus.Active)
            throw new SpaceException(TargetNotActive, "The target is not Active.");

        var (moved, skipped) = await MoveAsync(from.Id, to.Id, ct);

        // Residual window: a reactivation that lands after the check inside the transaction. It finds no personal Space (it was just turned
        // shared): ensure one now, as the handler of UserReactivated does. If it fails, the reconciliation of the personal Spaces repairs it.
        await EnsurePersonalIfReactivatedAsync(from.Id, ct);

        var ids = moved.Select(m => m.SpaceId).ToList();
        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.UserSpacesReassigned,
            AuditOutcome.Succeeded, null, from.Id,
            new Dictionary<string, string>
            {
                ["from"] = from.Id.ToString(),
                ["to"] = to.Id.ToString(),
                ["count"] = ids.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["spaces"] = string.Join(",", ids.Order()),
                ["personal"] = string.Join(",", moved.Where(m => m.WasPersonal).Select(m => m.SpaceId).Order()),
                ["skipped"] = string.Join(",", skipped.Order()),
            }, sourceAddress), ct);
        foreach (var m in moved)
            await events.PublishAsync(new SpaceOwnerChanged(m.SpaceId, from.Id, to.Id), ct);
        return ids;
    }

    private sealed record Moved(Guid SpaceId, bool WasPersonal);

    private async Task<(IReadOnlyList<Moved> Moved, IReadOnlyList<Guid> Skipped)> MoveAsync(Guid from, Guid to, CancellationToken ct) =>
        await unitOfWork.ExecuteAsync(async token =>
        {
            var moved = new List<Moved>();
            var skipped = new List<Guid>();
            var listed = await spaces.ListAsync(new SpaceQuery(Owner: new UserId(from)), token); // in the order of their names
            var byName = listed.Select((s, i) => (s.Id.Value, i)).ToDictionary(x => x.Value, x => x.i);
            // Locks in the order of Id, so two concurrent reassignments (or any other writer that locks several Spaces) cannot deadlock.
            // The row is read again with its lock: a Space that changed owner meanwhile stays as it is, and one being deleted is skipped.
            var locked = new List<Space>();
            foreach (var entry in listed.OrderBy(s => s.Id.Value))
            {
                var space = await spaces.GetForUpdateAsync(entry.Id, token);
                if (space is null || space.OwnerUserId.Value != from)
                    continue;
                if (space.State != SpaceState.Active)
                    skipped.Add(space.Id.Value);
                else
                    locked.Add(space);
            }
            // The origin is read again once the Spaces are locked (the check before the transaction may be old): if it is no longer
            // Deactivated, everything is undone. The writes come after this reading.
            if (locked.Count > 0 && !await StillDeactivatedAsync(from, token))
                throw new SpaceException(UserNotDeactivated, "The user is not deactivated.");
            foreach (var space in locked)
            {
                var wasPersonal = space.Kind == SpaceKind.Personal;
                space.ReassignFromDeactivatedOwner(new UserId(to), time.GetUtcNow());
                await spaces.UpdateAsync(space, token);
                moved.Add(new Moved(space.Id.Value, wasPersonal));
            }
            return ((IReadOnlyList<Moved>)moved.OrderBy(m => byName[m.SpaceId]).ToList(), (IReadOnlyList<Guid>)skipped);
        }, ct);

    private async Task<bool> StillDeactivatedAsync(Guid userId, CancellationToken ct) =>
        await identity.GetUserSummaryAsync(userId, ct) is { Status: IdentityUserStatus.Deactivated };

    private async Task EnsurePersonalIfReactivatedAsync(Guid userId, CancellationToken ct)
    {
        try
        {
            var user = await identity.GetUserSummaryAsync(userId, ct);
            if (user is not null and not { Status: IdentityUserStatus.Deactivated })
                await personalSpaces.EnsureAsync(userId, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The reassignment is committed; the reconciliation creates the missing personal Space.
        }
    }

    /// <summary>
    /// Destination of an admin (Q58, issue 0081): changing the owner of Spaces is the superadmin's, so an admin never gets to move any. Their own id
    /// is <c>cannot_take_ownership</c>, an assigned user <c>owner_change_requires_superadmin</c> and anyone else (or nobody) <c>user_not_manageable</c>,
    /// the same answer whether or not that user exists. The scope over the Spaces themselves (and the personal Space, Q67) is never reached.
    /// </summary>
    private async Task DenyDestinationAsync(CurrentPrincipal principal, Guid toUserId, string? sourceAddress, CancellationToken ct)
    {
        var code = toUserId == principal.UserId ? CannotTakeOwnership
            : await scope.CanManageUserAsync(principal, toUserId, ct) ? OwnerChangeRequiresSuperadmin
            : StorageAuthorizationErrorCodes.UserNotManageable;
        await DenyAsync(code, principal, toUserId, sourceAddress, ct);
    }

    private async Task DenyUnlessAsync(ManagementDecision decision, CurrentPrincipal principal, Guid targetId, string? sourceAddress, CancellationToken ct)
    {
        if (decision != ManagementDecision.Allowed)
            await DenyAsync(StorageAdministrationPolicy.ErrorCode(decision, forSpace: false), principal, targetId, sourceAddress, ct);
    }

    private async Task DenyAsync(string code, CurrentPrincipal principal, Guid targetId, string? sourceAddress, CancellationToken ct)
    {
        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.AccessDenied,
            AuditOutcome.Denied, null, targetId,
            new Dictionary<string, string> { ["operation"] = "reassign", ["error"] = code }, sourceAddress), ct);
        throw new SpaceException(code, "The principal cannot manage this user.");
    }
}
