using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Spaces;

/// <summary>Failures of the Space use cases that are not domain rules. They are <see cref="StorageDomainException"/> so adapters map one type.</summary>
public static class SpaceErrorCodes
{
    public const string SpaceNotFound = "space_not_found";
    public const string SpaceDeleting = "space_deleting";
    public const string OwnerNotFound = "owner_not_found";
    public const string OwnerNotActive = "owner_not_active";
    public const string InvalidOwner = "invalid_owner";
    public const string ConfirmationMismatch = "confirmation_mismatch";
    public const string PersonalSpaceInUse = "personal_space_in_use";
    public const string ConcurrentUpdate = "concurrent_update";
    public const string SpaceOwnerChanged = "space_owner_changed";
    public const string InteractiveSessionRequired = StorageAdministrationPolicy.InteractiveSessionRequiredCode;
}

/// <summary>A failed Space use case: <see cref="Code"/> is the stable error code (storage.md 5.2) the adapter maps to a status.</summary>
public sealed class SpaceException(string code, string? message = null) : Exception(message ?? code)
{
    public string Code { get; } = code;
}

public sealed record VersioningInput(bool Enabled, int? MaxVersions, int? MaxAgeDays);

/// <param name="Versioning">Null: the default policy of the installation.</param>
/// <param name="TrashDays">Null: the default of the installation.</param>
public sealed record CreateSpaceCommand(string? Name, Guid OwnerUserId, VersioningInput? Versioning = null, int? TrashDays = null, long? QuotaBytes = null);

public sealed record UpdateSpaceCommand(string? Name, int? TrashDays);

public sealed record VersioningView(bool Enabled, int? MaxVersions, int? MaxAgeDays);

/// <summary>A Space as the adapters see it (no Domain types). <c>Kind</c> is <c>personal</c> or <c>shared</c>; <c>State</c> is <c>active</c> or <c>deleting</c>.</summary>
public sealed record SpaceView(
    Guid Id, string Name, string Kind, Guid OwnerUserId, Guid RootNodeId, long? QuotaBytes, int TrashDays, VersioningView Versioning,
    string State, long UsedBytes, double? UsedPercent, DateTimeOffset CreatedAt, DateTimeOffset? OwnerInactiveSince = null, long ReservedBytes = 0)
{
    public static SpaceView From(Space s, long used, long reserved = 0) => new(s.Id.Value, s.Name.Value, s.Kind.ToString().ToLowerInvariant(), s.OwnerUserId.Value,
        s.RootNodeId.Value, s.QuotaBytes, s.TrashDays, new VersioningView(s.Versioning.Enabled, s.Versioning.MaxVersions, s.Versioning.MaxAgeDays),
        s.State.ToString().ToLowerInvariant(), used, Percent(used, s.QuotaBytes), s.CreatedAt, s.OwnerInactiveSince, reserved);

    /// <summary>Share of the quota used, capped at 100 (usage can exceed a quota lowered afterwards); null without a limit.</summary>
    private static double? Percent(long used, long? quota) => quota switch
    {
        null => null,
        0 => used == 0 ? 0 : 100,
        var q => Math.Min(100, Math.Round(used * 100.0 / q.Value, 2)),
    };
}

/// <summary>
/// Create and administer Spaces (issue 0050, storage.md 5.2, 6.1). Global operations (create, quota, owner) follow
/// <see cref="StorageAdministrationPolicy"/> and audit their denials here (the policy is pure); reading and editing a Space go through
/// <see cref="NodeAccessGuard"/> on its root Node.
/// </summary>
public sealed class SpaceUseCases(
    ISpaceRepository spaces,
    IStorageUnitOfWork unitOfWork,
    IUsageCounterStore usage,
    IIdentityQueries identity,
    StorageAdministrationGate gate,
    IStorageSettings settings,
    IAuthorizationService authorization,
    NodeAccessGuard guard,
    IAuditLog audit,
    IStorageEventPublisher events,
    TimeProvider time)
{
    public Task<SpaceView> CreateAsync(CurrentPrincipal principal, CreateSpaceCommand command, string? sourceAddress, CancellationToken ct) => TranslateAsync(() => CreateCoreAsync(principal, command, sourceAddress, ct));

    private async Task<SpaceView> CreateCoreAsync(CurrentPrincipal principal, CreateSpaceCommand command, string? sourceAddress, CancellationToken ct)
    {
        await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
        // Role and session first, so that a caller that may not create Spaces learns nothing about the owner.
        await DenyUnlessAsync(gate.ForRole(principal), null, command.OwnerUserId, "create", principal, sourceAddress, ct);
        // An admin that names an owner outside their scope gets the same 403 whether or not that user exists (no enumeration, issue 0081).
        await DenyUnlessAsync(await gate.ForNewSpaceOwnerAsync(principal, command.OwnerUserId, ct), null, command.OwnerUserId, "create", principal, sourceAddress, ct);
        var owner = await RequireOwnerAsync(command.OwnerUserId, ct);

        var current = settings.Current;
        var name = NodeName.Create(command.Name);
        var versioning = command.Versioning is { } v ? VersioningPolicy.Create(v.Enabled, v.MaxVersions, v.MaxAgeDays) : current.DefaultVersioning.ToPolicy();
        var now = time.GetUtcNow();
        var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), name, SpaceKind.Shared, new UserId(owner.Id), new UserId(principal.UserId),
            command.QuotaBytes, command.TrashDays ?? current.DefaultTrashDays, now, versioning);
        if (await spaces.NameExistsAsync(name.NormalizedName, ct))
            throw new StorageDomainException(StorageErrorCodes.SpaceNameTaken, "A Space with this name already exists.");

        await unitOfWork.ExecuteAsync<int>(async token =>
        {
            await spaces.AddAsync(space, root, token);
            await usage.TryAddAsync(UsageScope.ForSpace(space.Id), 0, null, token);
            return 0;
        }, ct);

        await RecordAsync(principal, StorageAuditActions.SpaceCreated, space, sourceAddress, new Dictionary<string, string> { ["name"] = space.Name.Value, ["owner"] = owner.Id.ToString() }, ct);
        await events.PublishAsync(new SpaceCreated(space.Id.Value, space.RootNodeId.Value, owner.Id, "shared", principal.UserId), ct);
        return SpaceView.From(space, 0);
    }

    /// <summary>The Spaces the principal can read, by name. Listing never audits (a denial just leaves the Space out).</summary>
    /// <remarks>
    /// A superadmin seeing Spaces of other users leaves one aggregated <c>storage.superadmin.access</c> per call (number of foreign Spaces,
    /// <c>operation=list</c>), not one per Space (decision local, 0050).
    /// </remarks>
    public Task<IReadOnlyList<SpaceView>> ListAsync(CurrentPrincipal principal, Guid? ownerUserId, bool? ownerInactive, string? sourceAddress, CancellationToken ct) =>
        TranslateAsync(() => ListCoreAsync(principal, ownerUserId, ownerInactive, sourceAddress, ct));

    private async Task<IReadOnlyList<SpaceView>> ListCoreAsync(CurrentPrincipal principal, Guid? ownerUserId, bool? ownerInactive, string? sourceAddress, CancellationToken ct)
    {
        await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
        var visible = new List<SpaceView>();
        var foreign = 0;
        var query = new SpaceQuery(ownerUserId is { } o ? new UserId(o) : null, SpaceState.Active, ownerInactive);
        foreach (var space in await spaces.ListAsync(query, ct))
        {
            if (await authorization.AuthorizeAsync(principal, NodeActions.Read, space.RootNodeId.Value, ct) is not AuthorizationDecision.Allowed allowed)
                continue;
            if (allowed.AuditAsSuperadmin)
                foreign++;
            var counter = await usage.GetAsync(UsageScope.ForSpace(space.Id), ct);
            visible.Add(SpaceView.From(space, counter.UsedBytes, counter.ReservedBytes));
        }
        if (foreign > 0)
        {
            await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.SuperadminAccess,
                AuditOutcome.Succeeded, null, null,
                new Dictionary<string, string> { ["operation"] = "list", ["foreignSpaces"] = foreign.ToString() }, sourceAddress), ct);
        }
        return visible;
    }

    public Task<SpaceView> GetAsync(CurrentPrincipal principal, Guid spaceId, string? sourceAddress, CancellationToken ct) => TranslateAsync(() => GetCoreAsync(principal, spaceId, sourceAddress, ct));

    private async Task<SpaceView> GetCoreAsync(CurrentPrincipal principal, Guid spaceId, string? sourceAddress, CancellationToken ct)
    {
        await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
        var space = await LoadAsync(spaceId, ct);
        await RequireNodeActionAsync(principal, NodeActions.Read, space, sourceAddress, ct);
        return await ViewAsync(space, ct);
    }

    public Task<SpaceView> UpdateAsync(CurrentPrincipal principal, Guid spaceId, UpdateSpaceCommand command, string? sourceAddress, CancellationToken ct) => TranslateAsync(() => UpdateCoreAsync(principal, spaceId, command, sourceAddress, ct));

    private async Task<SpaceView> UpdateCoreAsync(CurrentPrincipal principal, Guid spaceId, UpdateSpaceCommand command, string? sourceAddress, CancellationToken ct)
    {
        await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
        var space = await LoadAsync(spaceId, ct);
        await RequireNodeActionAsync(principal, NodeActions.Admin, space, sourceAddress, ct);
        RequireNotDeleting(space);

        var now = time.GetUtcNow();
        var details = new Dictionary<string, string>();
        if (command.Name is not null && NodeName.Create(command.Name) is var name && name.Value != space.Name.Value)
        {
            if (name.NormalizedName != space.Name.NormalizedName && await spaces.NameExistsAsync(name.NormalizedName, ct))
                throw new StorageDomainException(StorageErrorCodes.SpaceNameTaken, "A Space with this name already exists.");
            details["previousName"] = space.Name.Value;
            space.Rename(name, now);
            details["name"] = name.Value;
        }
        if (command.TrashDays is { } days && days != space.TrashDays)
        {
            details["previousTrashDays"] = space.TrashDays.ToString();
            space.SetTrashDays(days, now);
            details["trashDays"] = days.ToString();
        }

        if (details.Count == 0)
            return await ViewAsync(space, ct); // nothing changes: no write and no audit entry
        await unitOfWork.ExecuteAsync<int>(async token =>
        {
            await spaces.UpdateAsync(space, token);
            return 0;
        }, ct);
        await RecordAsync(principal, StorageAuditActions.SpaceUpdated, space, sourceAddress, details, ct);
        return await ViewAsync(space, ct);
    }

    /// <param name="quotaBytes">Null removes the limit. A quota below the current usage is accepted: it only blocks new uploads.</param>
    public Task<SpaceView> SetQuotaAsync(CurrentPrincipal principal, Guid spaceId, long? quotaBytes, string? sourceAddress, CancellationToken ct) => TranslateAsync(() => SetQuotaCoreAsync(principal, spaceId, quotaBytes, sourceAddress, ct));

    private async Task<SpaceView> SetQuotaCoreAsync(CurrentPrincipal principal, Guid spaceId, long? quotaBytes, string? sourceAddress, CancellationToken ct)
    {
        await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
        var space = await LoadAsync(spaceId, ct);
        await DenyUnlessAsync(gate.ForRole(principal), space, space.Id.Value, "quota", principal, sourceAddress, ct);
        await DenyUnlessAsync(await gate.ForSpaceAsync(principal, space.Id.Value, ct), space, space.Id.Value, "quota", principal, sourceAddress, ct);
        _ = await OwnerOfAsync(space, ct);
        RequireNotDeleting(space);

        var previous = space.QuotaBytes;
        space.SetQuota(quotaBytes, time.GetUtcNow());
        await unitOfWork.ExecuteAsync<int>(async token =>
        {
            await spaces.UpdateAsync(space, token);
            return 0;
        }, ct);
        await RecordAsync(principal, StorageAuditActions.QuotaChanged, space, sourceAddress,
            new Dictionary<string, string>
            {
                ["scope"] = "space",
                ["previousQuotaBytes"] = previous?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none",
                ["quotaBytes"] = quotaBytes?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none",
            }, ct);
        return await ViewAsync(space, ct);
    }

    /// <summary>
    /// Authorization.md 7.6: the Space must be in the scope of the principal and, for an admin, the destination must be a user in scope that is not themselves
    /// nor an assigned one (only the superadmin hands a Space to an assigned user). The write is conditional on the owner that was read: usage does not move
    /// (user quotas count what each user uploads, storage.md 2.6).
    /// </summary>
    public Task<SpaceView> ChangeOwnerAsync(CurrentPrincipal principal, Guid spaceId, Guid newOwnerUserId, string? sourceAddress, CancellationToken ct) => TranslateAsync(() => ChangeOwnerCoreAsync(principal, spaceId, newOwnerUserId, sourceAddress, ct));

    private async Task<SpaceView> ChangeOwnerCoreAsync(CurrentPrincipal principal, Guid spaceId, Guid newOwnerUserId, string? sourceAddress, CancellationToken ct)
    {
        await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
        var space = await LoadAsync(spaceId, ct);
        // Session, role and scope of the Space first, then the destination: an admin learns nothing about users outside their scope.
        await DenyUnlessAsync(gate.ForRole(principal), space, space.Id.Value, "owner", principal, sourceAddress, ct);
        await DenyUnlessAsync(await gate.ForSpaceAsync(principal, space.Id.Value, ct), space, space.Id.Value, "owner", principal, sourceAddress, ct);
        if (principal.Role != GlobalRole.Superadmin)
            await DenyDestinationAsync(principal, space, newOwnerUserId, sourceAddress, ct);
        RequireNotDeleting(space);
        if (space.Kind == SpaceKind.Personal)
            throw new StorageDomainException(StorageErrorCodes.PersonalSpaceOwnerFixed, "The owner of a personal Space cannot change.");

        var next = await RequireOwnerAsync(newOwnerUserId, ct);
        var previous = space.OwnerUserId.Value;
        if (previous == next.Id)
            return await ViewAsync(space, ct);

        // Conditional write: under the row lock the owner must still be the one that was authorized.
        var changed = await unitOfWork.ExecuteAsync(async token =>
        {
            var locked = await spaces.GetForUpdateAsync(space.Id, token) ?? throw new StorageDomainException(SpaceErrorCodes.SpaceNotFound, "The Space does not exist.");
            if (locked.OwnerUserId.Value != previous || locked.Kind != space.Kind)
                throw new StorageDomainException(SpaceErrorCodes.SpaceOwnerChanged, "The owner of the Space changed meanwhile.");
            RequireNotDeleting(locked);
            locked.ChangeOwner(new UserId(next.Id), time.GetUtcNow());
            await spaces.UpdateAsync(locked, token);
            return locked;
        }, ct);
        await RecordAsync(principal, StorageAuditActions.SpaceOwnerChanged, changed, sourceAddress,
            new Dictionary<string, string> { ["previousOwner"] = previous.ToString(), ["owner"] = next.Id.ToString() }, ct);
        await events.PublishAsync(new SpaceOwnerChanged(changed.Id.Value, previous, next.Id), ct);
        return await ViewAsync(changed, ct);
    }

    /// <summary>An admin always loses here: the code only says why (themselves, an assigned user or one out of scope), never whether the user exists.</summary>
    private async Task DenyDestinationAsync(CurrentPrincipal principal, Space space, Guid newOwnerUserId, string? sourceAddress, CancellationToken ct)
    {
        var code = newOwnerUserId == principal.UserId ? ReassignUserSpaces.CannotTakeOwnership
            : await gate.ForUserAsync(principal, newOwnerUserId, ct) == ManagementDecision.Allowed ? ReassignUserSpaces.OwnerChangeRequiresSuperadmin
            : StorageAuthorizationErrorCodes.UserNotManageable;
        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.AccessDenied,
            AuditOutcome.Denied, space.RootNodeId.Value, space.Id.Value,
            new Dictionary<string, string> { ["operation"] = "owner", ["error"] = code }, sourceAddress), ct);
        throw new StorageDomainException(code, "The principal cannot hand this Space to that user.");
    }

    private static async Task<T> TranslateAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (StorageDomainException e)
        {
            throw new SpaceException(e.Code, e.Message);
        }
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------------

    private async Task<Space> LoadAsync(Guid spaceId, CancellationToken ct) =>
        await spaces.GetAsync(new SpaceId(spaceId), ct) ?? throw new StorageDomainException(SpaceErrorCodes.SpaceNotFound, "The Space does not exist.");

    private static void RequireNotDeleting(Space space)
    {
        if (space.State == SpaceState.Deleting)
            throw new StorageDomainException(SpaceErrorCodes.SpaceDeleting, "The Space is being deleted.");
    }

    private async Task<SpaceView> ViewAsync(Space space, CancellationToken ct)
    {
        var counter = await usage.GetAsync(UsageScope.ForSpace(space.Id), ct);
        return SpaceView.From(space, counter.UsedBytes, counter.ReservedBytes);
    }

    /// <summary>The owner must exist (404) and be Active (409). Ownership of a Deactivated user's Space is not blocked: only the new owner is checked.</summary>
    private async Task<IdentityUserSummary> RequireOwnerAsync(Guid userId, CancellationToken ct)
    {
        if (userId == Guid.Empty)
            throw new StorageDomainException(SpaceErrorCodes.InvalidOwner, "The owner is required.");
        var user = await identity.GetUserSummaryAsync(userId, ct) ?? throw new StorageDomainException(SpaceErrorCodes.OwnerNotFound, "The owner does not exist.");
        if (user.Status != IdentityUserStatus.Active)
            throw new StorageDomainException(SpaceErrorCodes.OwnerNotActive, "The owner is not Active.");
        return user;
    }

    private async Task<IdentityUserSummary> OwnerOfAsync(Space space, CancellationToken ct) =>
        await identity.GetUserSummaryAsync(space.OwnerUserId.Value, ct) ?? throw new StorageDomainException(SpaceErrorCodes.OwnerNotFound, "The owner does not exist.");

    private async Task RequireNodeActionAsync(CurrentPrincipal principal, string action, Space space, string? sourceAddress, CancellationToken ct)
    {
        var result = await guard.RequireAsync(principal, action, space.RootNodeId.Value, sourceAddress, ct);
        if (!result.IsAllowed)
            throw new StorageDomainException(result.ErrorCode!, "The action is not allowed on this Space.");
    }

    private async Task DenyUnlessAsync(ManagementDecision decision, Space? space, Guid targetId, string operation, CurrentPrincipal principal, string? sourceAddress, CancellationToken ct)
    {
        if (decision == ManagementDecision.Allowed)
            return;
        var code = StorageAdministrationPolicy.ErrorCode(decision, forSpace: true);
        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.AccessDenied,
            AuditOutcome.Denied, space?.RootNodeId.Value, space?.Id.Value ?? targetId,
            new Dictionary<string, string> { ["operation"] = operation, ["error"] = code }, sourceAddress), ct);
        throw new StorageDomainException(code, "The principal cannot manage this Space.");
    }

    private Task RecordAsync(CurrentPrincipal principal, string action, Space space, string? sourceAddress, Dictionary<string, string> details, CancellationToken ct) =>
        audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), action, AuditOutcome.Succeeded,
            space.RootNodeId.Value, space.Id.Value, details, sourceAddress), ct);
}
