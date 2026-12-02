using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Devices;

/// <summary>Error codes of the <c>DeviceRoot</c> use cases that are not domain rules (<see cref="NodeException"/> carries them).</summary>
public static class DeviceRootErrorCodes
{
    public const string DeviceNotFound = "device_not_found";
    public const string DeviceRootInTrash = "device_root_in_trash";

    /// <summary>Without a destination: the Device is revoked, so it gets no automatic <c>DeviceRoot</c>.</summary>
    public const string DeviceNotActive = "device_not_active";

    /// <summary>Without a destination: the user of the Device is not <c>Active</c>, so there is no personal Space to put it in.</summary>
    public const string OwnerNotActive = "owner_not_active";
}

/// <summary>A <c>DeviceRoot</c> as <see cref="DeviceRoots"/> answers: <c>Created</c> is false if it already existed.</summary>
public sealed record DeviceRootEnsured(Guid NodeId, Guid SpaceId, bool Created);

/// <summary>
/// The <c>DeviceRoot</c> of each Device (issue 0054, storage.md 2.2, 6.3, 6.13). <see cref="EnsureAsync"/> is idempotent per (Space, Device): it looks
/// the <c>DeviceRoot</c> up with the Space and the Device, never by path, so one the user moved inside the Space is still the Device's. A
/// <c>DeviceRoot</c> in the trash counts as existing (<c>device_root_in_trash</c>). <see cref="ReconcileAsync"/> repairs a lost <c>DeviceLinked</c>.
/// It checks no permission: the callers are the event, the reconciliation and <see cref="DeviceRootProvisioning"/>, which authorizes first.
/// </summary>
public sealed class DeviceRoots(
    INodeRepository nodes,
    IDeviceRootRepository roots,
    IStorageUnitOfWork unitOfWork,
    PersonalSpaces personalSpaces,
    IIdentityQueries identity,
    IStorageSettings settings,
    IAuditLog audit,
    IStorageEventPublisher events,
    TimeProvider time)
{
    private const int PageSize = 100;
    private const int MaxNameAttempts = 1000;
    private const string FallbackName = "Dispositivo";

    /// <param name="deviceId">The Device.</param>
    /// <param name="parentNodeId">Null: under the root of the personal Space of the user of the Device (created first if missing).</param>
    /// <param name="requestedBy">The user that asked through the facade, for the audit; null when the system acts.</param>
    /// <param name="ct">Cancellation.</param>
    public Task<DeviceRootEnsured> EnsureAsync(Guid deviceId, Guid? parentNodeId, Guid? requestedBy, CancellationToken ct) =>
        NodeUseCases.TranslateAsync(() => EnsureCoreAsync(deviceId, parentNodeId, requestedBy, ct));

    private async Task<DeviceRootEnsured> EnsureCoreAsync(Guid deviceId, Guid? parentNodeId, Guid? requestedBy, CancellationToken ct)
    {
        var device = await identity.GetDeviceSummaryAsync(deviceId, ct) ?? throw new NodeException(DeviceRootErrorCodes.DeviceNotFound);
        var parentId = parentNodeId is { } given ? new NodeId(given) : await PersonalRootOfAsync(device, ct);
        var parent = await nodes.GetAsync(parentId, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        var deviceKey = new DeviceId(deviceId);

        // The destination is validated before looking for an existing DeviceRoot, so a bad destination is never answered with Ok.
        // device_root_nesting is only checked when something is created (the domain does it in CreateChild).
        if (parent.State == NodeState.Trashed)
            throw new NodeException(StorageErrorCodes.NodeInTrash);
        if (parent.Kind == NodeKind.File)
            throw new NodeException(StorageErrorCodes.ParentNotFolder);

        if (await ExistingAsync(parent.SpaceId, deviceKey, ct) is { } existing)
            return new DeviceRootEnsured(existing.Id.Value, existing.SpaceId.Value, false);

        for (var attempt = 1; attempt <= MaxNameAttempts; attempt++)
        {
            var name = NameFor(device.Name, attempt);
            Attempt result;
            try
            {
                result = await unitOfWork.ExecuteAsync(token => TryCreateAsync(parentId, deviceKey, name, token), ct);
            }
            catch (StorageDomainException e) when (e.Code == StorageErrorCodes.NameConflict)
            {
                continue; // another writer took the name between the check and the insert
            }
            catch (StorageDomainException e) when (e.Code == StorageErrorCodes.DeviceRootConflict)
            {
                // Another writer created this Device's DeviceRoot in the Space first (unique index): theirs is the one.
                var winner = await ExistingAsync(parent.SpaceId, deviceKey, ct);
                return winner is null ? throw new StorageBusyException("The DeviceRoot vanished while being created.", e)
                    : new DeviceRootEnsured(winner.Id.Value, winner.SpaceId.Value, false);
            }

            if (result.NameTaken)
                continue;
            var node = result.Node!;
            if (!result.Created)
                return new DeviceRootEnsured(node.Id.Value, node.SpaceId.Value, false);

            await PublishCreatedAsync(node, parentId, requestedBy, ct);
            return new DeviceRootEnsured(node.Id.Value, node.SpaceId.Value, true);
        }
        throw new StorageDomainException(StorageErrorCodes.NameConflict, "No free name for the DeviceRoot.");
    }

    private sealed record Attempt(Node? Node, bool Created, bool NameTaken);

    /// <summary>One short transaction: shared lock on the parent (storage.md 6.4), re-check under the lock, then the insert.</summary>
    private async Task<Attempt> TryCreateAsync(NodeId parentId, DeviceId device, NodeName name, CancellationToken ct)
    {
        var parent = await nodes.LockParentForInsertAsync(parentId, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        if (await ExistingAsync(parent.SpaceId, device, ct) is { } existing)
            return new Attempt(existing, false, false);
        if (await nodes.FindActiveChildAsync(parentId, name.NormalizedName, ct) is not null)
            return new Attempt(null, false, true);
        var ancestors = (await nodes.GetAncestorsAsync(parentId, ct)).Where(a => a.Depth > 0).Select(a => a.Node).ToList();
        var node = Node.CreateChild(NodeId.New(), NodeKind.DeviceRoot, name, parent, ancestors, settings.Current.MaxNodeDepth, device, time.GetUtcNow());
        await nodes.AddAsync(node, ct);
        return new Attempt(node, true, false);
    }

    /// <summary>The active <c>DeviceRoot</c> of the Device in the Space; <c>device_root_in_trash</c> if the only one is in the trash.</summary>
    private async Task<Node?> ExistingAsync(SpaceId space, DeviceId device, CancellationToken ct)
    {
        var found = await roots.FindAnyAsync(space, device, ct);
        return found is { State: NodeState.Trashed } ? throw new NodeException(DeviceRootErrorCodes.DeviceRootInTrash) : found;
    }

    private async Task<NodeId> PersonalRootOfAsync(IdentityDeviceSummary device, CancellationToken ct)
    {
        if (device.Status == IdentityDeviceStatus.Revoked)
            throw new NodeException(DeviceRootErrorCodes.DeviceNotActive);
        if (await identity.GetUserSummaryAsync(device.UserId, ct) is not { Status: IdentityUserStatus.Active })
            throw new NodeException(DeviceRootErrorCodes.OwnerNotActive);
        var space = await personalSpaces.EnsureAsync(device.UserId, ct) ?? throw new NodeException(DeviceRootErrorCodes.OwnerNotActive);
        return space.RootNodeId;
    }

    /// <summary>The Device name as a Node name (a <c>/</c> becomes <c>-</c>; one that is still not a name becomes <c>Dispositivo</c>), with <c> (n)</c> from the second attempt.</summary>
    private static NodeName NameFor(string deviceName, int attempt)
    {
        var text = deviceName.Replace('/', '-').Trim();
        if (!NodeName.TryCreate(text, out _))
            text = FallbackName;
        return NodeName.Create(attempt == 1 ? text : $"{text} ({attempt})");
    }

    private async Task PublishCreatedAsync(Node node, NodeId parentId, Guid? requestedBy, CancellationToken ct)
    {
        var device = node.DeviceId!.Value.Value;
        var details = new Dictionary<string, string>
        {
            ["deviceId"] = device.ToString(),
            ["name"] = node.Name.Value,
            ["spaceId"] = node.SpaceId.Value.ToString(),
            ["parentId"] = parentId.Value.ToString(),
        };
        if (requestedBy is { } user)
            details["requestedBy"] = user.ToString();
        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.System, StorageAuditActions.DeviceRootCreated, AuditOutcome.Succeeded,
            node.Id.Value, device, details, null), ct);
        await events.PublishAsync(new NodeCreated(node.Id.Value, node.SpaceId.Value, parentId.Value, "deviceroot"), ct);
        await events.PublishAsync(new DeviceRootCreated(node.Id.Value, device, node.SpaceId.Value), ct);
    }

    /// <summary>
    /// Creates the <c>DeviceRoot</c> of every Device that is not revoked and has none, active or in the trash, in any Space (storage.md 6.13).
    /// Returns how many it created. Each Device is rechecked right before and reread by <see cref="EnsureAsync"/>, because the listing may be stale.
    /// </summary>
    public async Task<int> ReconcileAsync(CancellationToken ct)
    {
        var created = 0;
        for (var skip = 0; ; skip += PageSize)
        {
            var page = await identity.ListActiveDevicesAsync(skip, PageSize, ct);
            var withRoot = await roots.ListDevicesWithDeviceRootAsync(page.Select(d => d.Id).ToList(), ct);
            foreach (var device in page.Where(d => !withRoot.Contains(d.Id)))
            {
                if ((await roots.ListDevicesWithDeviceRootAsync([device.Id], ct)).Count > 0)
                    continue;
                try
                {
                    if ((await EnsureAsync(device.Id, null, null, ct)).Created)
                        created++;
                }
                catch (NodeException e) when (e.Code is DeviceRootErrorCodes.DeviceNotFound or DeviceRootErrorCodes.DeviceNotActive or DeviceRootErrorCodes.OwnerNotActive)
                {
                    // Revoked or deactivated since the listing: nothing to repair.
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // One Device failing must not stop the rest: audit the failure (Application has no logger) and go on; the next start retries.
                    await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.System, StorageAuditActions.DeviceRootCreated, AuditOutcome.Failed,
                        null, device.Id, new Dictionary<string, string> { ["error"] = e is NodeException n ? n.Code : e.GetType().Name }, null), ct);
                }
            }
            if (page.Count < PageSize)
                return created;
        }
    }
}

/// <summary>
/// <see cref="IDeviceRootProvisioning"/> for Backup (issue 0054, storage.md 6.3): the Device must be the principal's user's and the principal needs
/// <c>backup.manage</c> on the destination. A denial is a result, audited as <c>storage.access.denied</c>.
/// </summary>
public sealed class DeviceRootProvisioning(DeviceRoots deviceRoots, IIdentityQueries identity, NodeAccessGuard guard, INodeRepository nodes, IAuditLog audit, TimeProvider time)
    : IDeviceRootProvisioning
{
    public async Task<DeviceRootResult> EnsureDeviceRootAsync(CurrentPrincipal principal, Guid deviceId, Guid parentNodeId, CancellationToken ct)
    {
        try
        {
            var device = await identity.GetDeviceSummaryAsync(deviceId, ct);
            if (device is null || device.UserId != principal.UserId)
            {
                // An unknown and a foreign Device are not told apart.
                await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.AccessDenied,
                    AuditOutcome.Denied, parentNodeId, deviceId,
                    new Dictionary<string, string> { ["operation"] = "ensure_device_root", ["error"] = "device_not_owned" }, null), ct);
                return new DeviceRootResult.Denied();
            }
            if (device.Status == IdentityDeviceStatus.Revoked)
                return new DeviceRootResult.Invalid(DeviceRootErrorCodes.DeviceNotActive);
            if (await nodes.GetAsync(new NodeId(parentNodeId), ct) is null)
                return new DeviceRootResult.Invalid(NodeErrorCodes.NodeNotFound);
            if (!(await guard.RequireAsync(principal, NodeActions.BackupManage, parentNodeId, null, ct)).IsAllowed)
                return new DeviceRootResult.Denied();

            var ensured = await deviceRoots.EnsureAsync(deviceId, parentNodeId, principal.UserId, ct);
            return new DeviceRootResult.Ok(ensured.NodeId);
        }
        catch (NodeException e)
        {
            return new DeviceRootResult.Invalid(e.Code);
        }
        catch (StorageBusyException)
        {
            return new DeviceRootResult.Busy();
        }
    }
}

/// <summary>Creates the <c>DeviceRoot</c> when Identity publishes <see cref="DeviceLinked"/> (issue 0054). Idempotent. Relinking publishes no such event (Q34).</summary>
public sealed class DeviceLinkedHandler(DeviceRoots deviceRoots) : IIdentityEventHandler<DeviceLinked>
{
    public async Task HandleAsync(DeviceLinked @event, CancellationToken ct)
    {
        try
        {
            await deviceRoots.EnsureAsync(@event.DeviceId, null, null, ct);
        }
        catch (NodeException e) when (e.Code is DeviceRootErrorCodes.DeviceNotFound or DeviceRootErrorCodes.DeviceNotActive or DeviceRootErrorCodes.OwnerNotActive)
        {
            // The Device was revoked, or its user deactivated, after the event: it gets no DeviceRoot.
        }
    }
}
