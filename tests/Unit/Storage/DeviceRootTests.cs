using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Devices;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;
using StoragePrincipalType = DeviceCloud.Storage.Domain.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>In-memory tree plus the DeviceRoot reads of issue 0054. It delegates what 0052 already fakes and adds the DeviceRoot rules.</summary>
internal sealed class DeviceRootNodes(FakeSpaceRepository spaces) : INodeRepository, IDeviceRootRepository
{
    private readonly FakeNodeRepository _inner = new();

    public IEnumerable<Node> All => _inner.Nodes.Values.Concat(spaces.Roots.Values);

    /// <summary>Runs just before a Node is inserted: lets a test play the concurrent writer.</summary>
    public Action<Node>? BeforeAdd { get; set; }

    public int Inserts { get; private set; }

    public Node Find(NodeId id) => All.Single(n => n.Id == id);

    public void Put(Node node) => _inner.Nodes[node.Id] = node;

    public Task<Node?> GetAsync(NodeId id, CancellationToken ct) => Task.FromResult(All.FirstOrDefault(n => n.Id == id));

    public Task<IReadOnlySet<string>> FindActiveChildNamesAsync(NodeId parentId, IReadOnlyCollection<string> normalizedNames, CancellationToken ct) => throw new NotSupportedException();

    public Task<Node?> FindActiveChildAsync(NodeId parentId, string normalizedName, CancellationToken ct) =>
        Task.FromResult(All.FirstOrDefault(n => n.ParentId == parentId && n.State == NodeState.Active && n.Name.NormalizedName == normalizedName));

    public Task<IReadOnlyList<NodeAncestor>> GetAncestorsAsync(NodeId id, CancellationToken ct)
    {
        var list = new List<NodeAncestor>();
        for (var current = All.FirstOrDefault(n => n.Id == id); current is not null; current = current.ParentId is { } p ? All.FirstOrDefault(n => n.Id == p) : null)
            list.Add(new NodeAncestor(current, list.Count));
        return Task.FromResult<IReadOnlyList<NodeAncestor>>(list);
    }

    public Task AddAsync(Node node, CancellationToken ct)
    {
        BeforeAdd?.Invoke(node);
        if (All.Any(n => n.ParentId == node.ParentId && n.State == NodeState.Active && n.Name.NormalizedName == node.Name.NormalizedName))
            throw new StorageDomainException(StorageErrorCodes.NameConflict);
        if (node.Kind == NodeKind.DeviceRoot && All.Any(n => n.Kind == NodeKind.DeviceRoot && n.State == NodeState.Active && n.SpaceId == node.SpaceId && n.DeviceId == node.DeviceId))
            throw new StorageDomainException(StorageErrorCodes.DeviceRootConflict);
        _inner.Nodes[node.Id] = node;
        Inserts++;
        return Task.CompletedTask;
    }

    public async Task<Node?> LockParentForInsertAsync(NodeId parentId, CancellationToken ct)
    {
        var parent = await GetAsync(parentId, ct);
        if (parent is { State: NodeState.Trashed })
            throw new StorageDomainException(StorageErrorCodes.NodeInTrash);
        return parent;
    }

    public Task<Node?> FindDeviceRootAsync(SpaceId space, DeviceId device, CancellationToken ct) =>
        Task.FromResult(All.FirstOrDefault(n => n.Kind == NodeKind.DeviceRoot && n.State == NodeState.Active && n.SpaceId == space && n.DeviceId == device));

    public Task<Node?> FindAnyAsync(SpaceId space, DeviceId device, CancellationToken ct)
    {
        var found = All.Where(n => n.Kind == NodeKind.DeviceRoot && n.SpaceId == space && n.DeviceId == device).ToList();
        return Task.FromResult(found.FirstOrDefault(n => n.State == NodeState.Active) ?? found.FirstOrDefault());
    }

    public Task<IReadOnlySet<Guid>> ListDevicesWithDeviceRootAsync(IReadOnlyCollection<Guid> deviceIds, CancellationToken ct) =>
        Task.FromResult<IReadOnlySet<Guid>>(All.Where(n => n.Kind == NodeKind.DeviceRoot && n.DeviceId is { } d && deviceIds.Contains(d.Value)).Select(n => n.DeviceId!.Value.Value).ToHashSet());

    public Task<IReadOnlyList<NodeId>> ListDeviceRootIdsAsync(DeviceId device, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<NodeId>>(All.Where(n => n.Kind == NodeKind.DeviceRoot && n.State == NodeState.Active && n.DeviceId == device).Select(n => n.Id).ToList());

    public Task<Page<NodeListItem>> ListChildrenAsync(NodeId parentId, ChildrenQuery query, CancellationToken ct) => throw new NotSupportedException();
    public Task<bool> IsInSubtreeAsync(NodeId node, IReadOnlyCollection<NodeId> roots, CancellationToken ct) => throw new NotSupportedException();
    public Task<int> CountSubtreeAsync(NodeId root, int limit, CancellationToken ct) => throw new NotImplementedException();
    public Task<IReadOnlyList<NodeId>> ListSubtreeIdsAsync(NodeId root, int limit, CancellationToken ct) => throw new NotImplementedException();
    public Task<SubtreeTransfer> GetSubtreeTransferAsync(NodeId root, CancellationToken ct) => throw new NotImplementedException();

    public Task MoveAsync(NodeId id, NodeId newParentId, NodeName name, CancellationToken ct) => throw new NotSupportedException();
    public Task RenameAsync(NodeId id, NodeName name, CancellationToken ct) => throw new NotSupportedException();
    public Task<SubtreeStats> GetSubtreeStatsAsync(NodeId root, CancellationToken ct) => throw new NotSupportedException();
    public Task LockTreeAsync(SpaceId space, CancellationToken ct) => throw new NotSupportedException();
    public Task<Node?> LockForUpdateAsync(NodeId id, CancellationToken ct) => throw new NotSupportedException();
    public Task LockSubtreeForUpdateAsync(NodeId root, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<Node>> LockNodesInOrderAsync(IReadOnlyList<NodeLockRequest> requests, CancellationToken ct) => throw new NotSupportedException();
    public Task<int> TrashSubtreeAsync(NodeId root, PrincipalRef by, DateTimeOffset at, CancellationToken ct) => throw new NotSupportedException();
    public Task<int> RestoreSubtreeAsync(NodeId trashRoot, NodeId parentId, NodeName name, CancellationToken ct) => throw new NotSupportedException();
    public Task<Page<TrashEntry>> ListTrashAsync(SpaceId space, TrashQuery query, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyDictionary<NodeId, TrashEntryDetails>> DescribeTrashRootsAsync(IReadOnlyCollection<NodeId> roots, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<NodeId>> ListExpiredTrashRootsAsync(DateTimeOffset now, int batch, CancellationToken ct) => throw new NotSupportedException();
    public Task<PurgeResult> PurgeTrashedSubtreeAsync(NodeId trashRoot, int batch, CancellationToken ct) => throw new NotSupportedException();
}

/// <summary>Users of <see cref="FakeIdentityQueries"/> plus Devices.</summary>
internal sealed class DeviceIdentity : IIdentityQueries
{
    public Task<string?> GetAiCredentialLabelAsync(AiCredentialRef credential, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<CurrentPrincipal?> GetAiCredentialPrincipalAsync(AiCredentialRef credential, CancellationToken ct) => throw new NotSupportedException();
    public FakeIdentityQueries Users { get; } = new();
    public List<IdentityDeviceSummary> Devices { get; } = [];

    /// <summary>Called before each Device read answers (to play a concurrent writer in the middle of a reconciliation).</summary>
    public Action<Guid>? OnGetDevice { get; set; }

    public IdentityDeviceSummary AddDevice(Guid userId, string name, IdentityDeviceStatus status = IdentityDeviceStatus.Active)
    {
        var device = new IdentityDeviceSummary(Guid.NewGuid(), userId, name, IdentityDevicePlatform.Linux, status);
        Devices.Add(device);
        return device;
    }

    public Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct) => Users.GetUserSummaryAsync(userId, ct);
    public Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct) => Users.IsUserActiveAsync(userId, ct);
    public Task<IReadOnlyList<IdentityUserSummary>> ListUsersAsync(IdentityUserFilter filter, CancellationToken ct) => Users.ListUsersAsync(filter, ct);

    public Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken ct) => throw new NotSupportedException();
    public Task<Guid?> GetDeviceOwnerAsync(Guid deviceId, CancellationToken ct) =>
        Task.FromResult(Devices.Where(d => d.Id == deviceId).Select(d => (Guid?)d.UserId).FirstOrDefault());

    public Task<IdentityDeviceSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct)
    {
        OnGetDevice?.Invoke(deviceId);
        return Task.FromResult(Devices.FirstOrDefault(d => d.Id == deviceId));
    }

    public Task<IReadOnlyList<IdentityDeviceSummary>> ListActiveDevicesAsync(int skip, int take, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<IdentityDeviceSummary>>(Devices.Where(d => d.Status != IdentityDeviceStatus.Revoked).Skip(skip).Take(take).ToList());
    public Task<IReadOnlyList<IdentityDeviceSummary>> ListAllDevicesAsync(int skip, int take, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<IdentityDeviceSummary>>(Devices.Where(d => d.Status != IdentityDeviceStatus.Revoked).Skip(skip).Take(take).ToList());
}

/// <summary>Allows any action on a Node of a Space the principal owns (the provisional authorization, for nested Nodes too).</summary>
internal sealed class OwnerOfSpaceAuthorization(DeviceRootNodes nodes, FakeSpaceRepository spaces) : IAuthorizationService
{
    public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct)
    {
        var node = nodes.All.FirstOrDefault(n => n.Id.Value == nodeId);
        if (node is null) return Task.FromResult<AuthorizationDecision>(new AuthorizationDecision.Denied(DenialReason.NodeNotFound));
        return Task.FromResult<AuthorizationDecision>(spaces.Spaces[node.SpaceId].OwnerUserId.Value == principal.UserId
            ? new AuthorizationDecision.Allowed(false)
            : new AuthorizationDecision.Denied(DenialReason.NotPermitted));
    }
}

/// <summary>Issue 0054 (storage.md 2.2, 6.3, 6.13): the DeviceRoot of every Device, by event, by facade and by reconciliation.</summary>
public class DeviceRootTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeSpaceRepository _spaces = new();
    private readonly DeviceRootNodes _nodes;
    private readonly DeviceIdentity _identity = new();
    private readonly FakeAuditLog _audit = new();
    private readonly CapturingStorageEvents _events = new();
    private readonly PersonalSpaces _personal;
    private readonly DeviceRoots _sut;
    private readonly DeviceRootProvisioning _facade;
    private readonly DeviceLinkedHandler _handler;
    private readonly IdentityUserSummary _lucia;
    private readonly IdentityUserSummary _pablo;

    public DeviceRootTests()
    {
        _nodes = new DeviceRootNodes(_spaces);
        var time = new FakeTimeProvider(Now);
        var settings = new FixedStorageSettings();
        var unitOfWork = new FakeUnitOfWork();
        _personal = new PersonalSpaces(_spaces, unitOfWork, new FakeUsageCounters(), new FakeUserQuotas(), _identity, settings, _audit, _events, time);
        _sut = new DeviceRoots(_nodes, _nodes, unitOfWork, _personal, _identity, settings, _audit, _events, time);
        _facade = new DeviceRootProvisioning(_sut, _identity, new NodeAccessGuard(new OwnerOfSpaceAuthorization(_nodes, _spaces), _audit, time), _nodes, _audit, time);
        _handler = new DeviceLinkedHandler(_sut);
        _lucia = _identity.Users.Add("lucia");
        _pablo = _identity.Users.Add("pablo");
    }

    private static CurrentPrincipal Principal(IdentityUserSummary user) => new(PrincipalType.User, user.Id, user.Id, user.Role, null, Guid.NewGuid(), SessionKind.Pwa);

    private async Task<Space> PersonalOfAsync(IdentityUserSummary user) => (await _personal.EnsureAsync(user.Id, default))!;

    private Node RootOf(Space space) => _nodes.Find(space.RootNodeId);

    private Node AddFolder(Node parent, string name, NodeKind kind = NodeKind.Folder, Guid? device = null)
    {
        var ancestors = new List<Node>();
        for (var p = parent.ParentId; p is { } id; p = _nodes.Find(id).ParentId)
            ancestors.Add(_nodes.Find(id));
        var node = Node.CreateChild(NodeId.New(), kind, NodeName.Create(name), parent, ancestors, 128, kind == NodeKind.DeviceRoot ? new DeviceId(device ?? Guid.NewGuid()) : null, Now);
        _nodes.Put(node);
        return node;
    }

    private IEnumerable<Node> DeviceRootsOf(Guid device) => _nodes.All.Where(n => n.Kind == NodeKind.DeviceRoot && n.DeviceId == new DeviceId(device));

    private static Task LinkedAsync(DeviceLinkedHandler handler, IdentityDeviceSummary device) =>
        handler.HandleAsync(new DeviceLinked(device.Id, device.UserId, "linux"), default);

    // Escenario: vincular un Dispositivo
    [Fact]
    public async Task Linking_a_Device_creates_its_DeviceRoot_under_the_root_of_the_personal_Space_audits_it_and_publishes_the_events()
    {
        var space = await PersonalOfAsync(_lucia);
        var device = _identity.AddDevice(_lucia.Id, "Móvil de Lucía");
        _audit.Records.Clear();
        _events.Published.Clear();

        await LinkedAsync(_handler, device);

        var created = Assert.Single(DeviceRootsOf(device.Id));
        Assert.Equal("Móvil de Lucía", created.Name.Value);
        Assert.Equal(space.RootNodeId, created.ParentId);
        Assert.Equal(new DeviceId(device.Id), created.DeviceId);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(StorageAuditActions.DeviceRootCreated, record.Action);
        Assert.Equal(AuditPrincipal.System, record.Principal);
        Assert.Equal(created.Id.Value, record.NodeId);
        Assert.Equal(device.Id.ToString(), record.Details["deviceId"]);
        Assert.Contains(_events.Published, e => e is DeviceRootCreated d && d.NodeId == created.Id.Value && d.DeviceId == device.Id && d.SpaceId == space.Id.Value);
        Assert.Contains(_events.Published, e => e is NodeCreated { Kind: "deviceroot" } n && n.NodeId == created.Id.Value);
    }

    // Escenario: vincular sin Espacio personal
    [Fact]
    public async Task Linking_without_a_personal_Space_creates_the_Space_first_and_then_the_DeviceRoot_under_its_root()
    {
        var device = _identity.AddDevice(_lucia.Id, "Móvil de Lucía");
        Assert.Null(await _spaces.FindPersonalAsync(new UserId(_lucia.Id), default));

        await LinkedAsync(_handler, device);

        var space = (await _spaces.FindPersonalAsync(new UserId(_lucia.Id), default))!;
        Assert.Equal(space.RootNodeId, Assert.Single(DeviceRootsOf(device.Id)).ParentId);
    }

    // Escenario: nombre ocupado
    [Fact]
    public async Task A_name_already_taken_in_the_root_gets_the_suffix_2_and_then_3()
    {
        var space = await PersonalOfAsync(_lucia);
        AddFolder(RootOf(space), "Móvil de Lucía");
        var first = _identity.AddDevice(_lucia.Id, "Móvil de Lucía");
        var second = _identity.AddDevice(_lucia.Id, "móvil de lucía");

        await LinkedAsync(_handler, first);
        await LinkedAsync(_handler, second);

        Assert.Equal("Móvil de Lucía (2)", Assert.Single(DeviceRootsOf(first.Id)).Name.Value);
        Assert.Equal("móvil de lucía (3)", Assert.Single(DeviceRootsOf(second.Id)).Name.Value);
    }

    [Fact]
    public async Task A_Device_name_with_a_slash_is_stored_with_a_dash_and_one_that_is_not_a_name_gets_a_fallback()
    {
        await PersonalOfAsync(_lucia);
        var slash = _identity.AddDevice(_lucia.Id, "PC de casa/oficina");
        var dots = _identity.AddDevice(_lucia.Id, "..");

        await LinkedAsync(_handler, slash);
        await LinkedAsync(_handler, dots);

        Assert.Equal("PC de casa-oficina", Assert.Single(DeviceRootsOf(slash.Id)).Name.Value);
        Assert.Equal("Dispositivo", Assert.Single(DeviceRootsOf(dots.Id)).Name.Value);
    }

    [Fact]
    public async Task A_duplicated_DeviceLinked_creates_one_DeviceRoot_and_audits_once()
    {
        await PersonalOfAsync(_lucia);
        var device = _identity.AddDevice(_lucia.Id, "Móvil");
        await LinkedAsync(_handler, device);
        _audit.Records.Clear();
        _events.Published.Clear();

        await LinkedAsync(_handler, device);

        Assert.Single(DeviceRootsOf(device.Id));
        Assert.Empty(_audit.Records);
        Assert.Empty(_events.Published);
    }

    [Fact]
    public async Task DeviceLinked_of_an_unknown_Device_a_revoked_one_or_a_deactivated_owner_creates_nothing_and_does_not_throw()
    {
        await PersonalOfAsync(_lucia);
        var revoked = _identity.AddDevice(_lucia.Id, "Viejo", IdentityDeviceStatus.Revoked);
        var off = _identity.Users.Add("off", status: IdentityUserStatus.Deactivated);
        var ofOff = _identity.AddDevice(off.Id, "De off");

        await _handler.HandleAsync(new DeviceLinked(Guid.NewGuid(), _lucia.Id, "linux"), default);
        await LinkedAsync(_handler, revoked);
        await LinkedAsync(_handler, ofOff);

        Assert.DoesNotContain(_nodes.All, n => n.Kind == NodeKind.DeviceRoot);
        Assert.Null(await _spaces.FindPersonalAsync(new UserId(off.Id), default));
    }

    // Escenario: DeviceRoot movido dentro del Espacio (Q44)
    [Fact]
    public async Task A_DeviceRoot_moved_inside_the_Space_is_found_by_Space_and_Device_not_by_path()
    {
        var space = await PersonalOfAsync(_lucia);
        var device = _identity.AddDevice(_lucia.Id, "Móvil de Lucía");
        await LinkedAsync(_handler, device);
        var original = Assert.Single(DeviceRootsOf(device.Id));
        var backups = AddFolder(RootOf(space), "Backups");
        _nodes.Put(Node.Rehydrate(original.Id, original.SpaceId, backups.Id, original.Kind, original.Name, original.DeviceId, original.State, null, null, null, null, original.CreatedAt, original.UpdatedAt));
        _audit.Records.Clear();

        var reconciled = await _sut.ReconcileAsync(default);
        var ensured = await _sut.EnsureAsync(device.Id, null, null, default);

        Assert.Equal(0, reconciled);
        Assert.Equal(original.Id.Value, ensured.NodeId);
        Assert.False(ensured.Created);
        Assert.Single(DeviceRootsOf(device.Id));
        Assert.Empty(_audit.Records);
    }

    // Escenario: DeviceRoot en la papelera
    [Fact]
    public async Task A_DeviceRoot_in_the_trash_is_not_recreated_by_the_reconciliation_and_EnsureDeviceRoot_answers_device_root_in_trash()
    {
        await PersonalOfAsync(_lucia);
        var device = _identity.AddDevice(_lucia.Id, "Móvil de Lucía");
        await LinkedAsync(_handler, device);
        var root = Assert.Single(DeviceRootsOf(device.Id));
        root.Trash(new PrincipalRef(StoragePrincipalType.User, _lucia.Id, new UserId(_lucia.Id)), root.Id, Now);

        var reconciled = await _sut.ReconcileAsync(default);
        var error = await Assert.ThrowsAsync<NodeException>(() => _sut.EnsureAsync(device.Id, null, null, default));

        Assert.Equal(0, reconciled);
        Assert.Equal("device_root_in_trash", error.Code);
        Assert.Single(DeviceRootsOf(device.Id));
    }

    // Escenario: destino indicado por un Job
    [Fact]
    public async Task The_facade_creates_the_DeviceRoot_under_the_destination_and_a_second_call_returns_the_same_Node()
    {
        var space = await PersonalOfAsync(_lucia);
        var family = AddFolder(RootOf(space), "Familia");
        var backups = AddFolder(family, "Backups");
        var device = _identity.AddDevice(_lucia.Id, "Móvil de Lucía");

        var first = await _facade.EnsureDeviceRootAsync(Principal(_lucia), device.Id, backups.Id.Value, default);
        var second = await _facade.EnsureDeviceRootAsync(Principal(_lucia), device.Id, backups.Id.Value, default);

        var ok = Assert.IsType<DeviceRootResult.Ok>(first);
        Assert.Equal(ok, second);
        var created = Assert.Single(DeviceRootsOf(device.Id));
        Assert.Equal(backups.Id, created.ParentId);
        Assert.Equal(created.Id.Value, ok.DeviceRootNodeId);
        Assert.Single(_audit.Records, r => r.Action == StorageAuditActions.DeviceRootCreated);
    }

    [Fact]
    public async Task The_facade_finds_the_DeviceRoot_of_the_Space_even_if_it_lives_elsewhere_than_the_destination()
    {
        var space = await PersonalOfAsync(_lucia);
        var device = _identity.AddDevice(_lucia.Id, "Móvil de Lucía");
        await LinkedAsync(_handler, device);
        var existing = Assert.Single(DeviceRootsOf(device.Id));
        var backups = AddFolder(RootOf(space), "Backups");

        var result = await _facade.EnsureDeviceRootAsync(Principal(_lucia), device.Id, backups.Id.Value, default);

        Assert.Equal(existing.Id.Value, Assert.IsType<DeviceRootResult.Ok>(result).DeviceRootNodeId);
        Assert.Single(DeviceRootsOf(device.Id));
    }

    // Escenario: permiso denegado en el destino
    [Fact]
    public async Task The_facade_is_Denied_and_audits_access_denied_when_the_destination_is_in_a_Space_without_permission()
    {
        var pabloSpace = await PersonalOfAsync(_pablo);
        var folder = AddFolder(RootOf(pabloSpace), "Backups");
        var device = _identity.AddDevice(_lucia.Id, "Móvil de Lucía");
        _audit.Records.Clear();

        var result = await _facade.EnsureDeviceRootAsync(Principal(_lucia), device.Id, folder.Id.Value, default);

        Assert.IsType<DeviceRootResult.Denied>(result);
        Assert.Empty(DeviceRootsOf(device.Id));
        var denied = Assert.Single(_audit.Records);
        Assert.Equal(StorageAuditActions.AccessDenied, denied.Action);
        Assert.Equal(AuditOutcome.Denied, denied.Outcome);
        Assert.Equal(folder.Id.Value, denied.NodeId);
        Assert.Equal(NodeActions.BackupManage, denied.Details["action"]);
    }

    // Escenario: Dispositivo ajeno
    [Fact]
    public async Task The_facade_is_Denied_for_a_Device_of_another_user_and_audits_it()
    {
        var luciaSpace = await PersonalOfAsync(_lucia);
        var pabloDevice = _identity.AddDevice(_pablo.Id, "Móvil de Pablo");
        _audit.Records.Clear();

        var result = await _facade.EnsureDeviceRootAsync(Principal(_lucia), pabloDevice.Id, luciaSpace.RootNodeId.Value, default);

        Assert.IsType<DeviceRootResult.Denied>(result);
        Assert.Empty(DeviceRootsOf(pabloDevice.Id));
        Assert.Equal(StorageAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
    }

    [Fact]
    public async Task The_facade_answers_the_stable_codes_for_unknown_destination_file_destination_and_nesting()
    {
        var space = await PersonalOfAsync(_lucia);
        var device = _identity.AddDevice(_lucia.Id, "Móvil");
        var other = _identity.AddDevice(_lucia.Id, "Tablet");
        var file = AddFolder(RootOf(space), "nota.txt", NodeKind.File);
        var existingRoot = AddFolder(RootOf(space), "Otro", NodeKind.DeviceRoot);
        var principal = Principal(_lucia);

        Assert.Equal(new DeviceRootResult.Invalid("node_not_found"), await _facade.EnsureDeviceRootAsync(principal, device.Id, Guid.NewGuid(), default));
        Assert.Equal(new DeviceRootResult.Invalid("parent_not_folder"), await _facade.EnsureDeviceRootAsync(principal, device.Id, file.Id.Value, default));
        Assert.Equal(new DeviceRootResult.Invalid("device_root_nesting"), await _facade.EnsureDeviceRootAsync(principal, other.Id, existingRoot.Id.Value, default));
    }

    [Fact]
    public async Task The_facade_answers_device_root_in_trash_and_node_in_trash()
    {
        var space = await PersonalOfAsync(_lucia);
        var device = _identity.AddDevice(_lucia.Id, "Móvil");
        await LinkedAsync(_handler, device);
        var root = Assert.Single(DeviceRootsOf(device.Id));
        root.Trash(new PrincipalRef(StoragePrincipalType.User, _lucia.Id, new UserId(_lucia.Id)), root.Id, Now);
        var folder = AddFolder(RootOf(space), "Backups");
        folder.Trash(new PrincipalRef(StoragePrincipalType.User, _lucia.Id, new UserId(_lucia.Id)), folder.Id, Now);
        var tablet = _identity.AddDevice(_lucia.Id, "Tablet");

        Assert.Equal(new DeviceRootResult.Invalid("device_root_in_trash"), await _facade.EnsureDeviceRootAsync(Principal(_lucia), device.Id, RootOf(space).Id.Value, default));
        Assert.Equal(new DeviceRootResult.Invalid("node_in_trash"), await _facade.EnsureDeviceRootAsync(Principal(_lucia), tablet.Id, folder.Id.Value, default));
    }

    // Escenario: evento perdido
    [Fact]
    public async Task Reconciliation_creates_the_DeviceRoot_of_Active_and_RelinkRequired_Devices_only_for_Devices_without_any_and_a_second_run_creates_none()
    {
        await PersonalOfAsync(_lucia);
        var lost = _identity.AddDevice(_lucia.Id, "Perdido");
        var waiting = _identity.AddDevice(_lucia.Id, "Esperando", IdentityDeviceStatus.RelinkRequired);
        _identity.AddDevice(_lucia.Id, "Revocado", IdentityDeviceStatus.Revoked);
        var has = _identity.AddDevice(_lucia.Id, "Con raíz");
        await LinkedAsync(_handler, has);
        var offUser = _identity.Users.Add("off", status: IdentityUserStatus.Deactivated);
        var ofOff = _identity.AddDevice(offUser.Id, "De off");

        var created = await _sut.ReconcileAsync(default);

        Assert.Equal(2, created);
        Assert.Single(DeviceRootsOf(lost.Id));
        Assert.Single(DeviceRootsOf(waiting.Id));
        Assert.Single(DeviceRootsOf(has.Id));
        Assert.Empty(DeviceRootsOf(ofOff.Id));
        Assert.Equal(0, await _sut.ReconcileAsync(default));
    }

    [Fact]
    public async Task Reconciliation_does_not_create_a_second_DeviceRoot_for_a_Device_that_has_one_in_a_shared_Space()
    {
        await PersonalOfAsync(_lucia);
        var device = _identity.AddDevice(_lucia.Id, "Móvil");
        var (shared, sharedRoot) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Familia"), SpaceKind.Shared, new UserId(_lucia.Id), null, null, 30, Now);
        _spaces.Spaces[shared.Id] = shared;
        _spaces.Roots[shared.Id] = sharedRoot;
        AddFolder(sharedRoot, "Móvil", NodeKind.DeviceRoot, device.Id);

        Assert.Equal(0, await _sut.ReconcileAsync(default));
        Assert.Single(DeviceRootsOf(device.Id));
    }

    [Fact]
    public async Task Reconciliation_rereads_the_Device_and_skips_one_revoked_or_given_a_DeviceRoot_by_the_event_in_the_meantime()
    {
        await PersonalOfAsync(_lucia);
        var first = _identity.AddDevice(_lucia.Id, "Primero");
        var second = _identity.AddDevice(_lucia.Id, "Segundo");
        _identity.OnGetDevice = id =>
        {
            if (id == first.Id)
                _identity.Devices[_identity.Devices.FindIndex(d => d.Id == id)] = first with { Status = IdentityDeviceStatus.Revoked };
        };

        var created = await _sut.ReconcileAsync(default);

        Assert.Equal(1, created);
        Assert.Empty(DeviceRootsOf(first.Id));
        Assert.Single(DeviceRootsOf(second.Id));
    }

    // Carreras
    [Fact]
    public async Task A_concurrent_writer_that_creates_the_same_DeviceRoot_before_the_insert_makes_the_loser_return_that_Node()
    {
        var space = await PersonalOfAsync(_lucia);
        var device = _identity.AddDevice(_lucia.Id, "Móvil");
        Node? winner = null;
        _nodes.BeforeAdd = node =>
        {
            _nodes.BeforeAdd = null;
            winner = AddFolder(RootOf(space), "Ganador", NodeKind.DeviceRoot, device.Id);
        };

        var ensured = await _sut.EnsureAsync(device.Id, null, null, default);

        Assert.False(ensured.Created);
        Assert.Equal(winner!.Id.Value, ensured.NodeId);
        Assert.Single(DeviceRootsOf(device.Id));
        Assert.DoesNotContain(_audit.Records, r => r.Action == StorageAuditActions.DeviceRootCreated);
    }

    [Fact]
    public async Task A_folder_with_the_name_created_between_the_check_and_the_insert_moves_the_DeviceRoot_to_the_next_suffix()
    {
        var space = await PersonalOfAsync(_lucia);
        var device = _identity.AddDevice(_lucia.Id, "Móvil");
        _nodes.BeforeAdd = _ =>
        {
            _nodes.BeforeAdd = null;
            AddFolder(RootOf(space), "Móvil");
        };

        await _sut.EnsureAsync(device.Id, null, null, default);

        Assert.Equal("Móvil (2)", Assert.Single(DeviceRootsOf(device.Id)).Name.Value);
    }

    [Fact]
    public async Task EnsureAsync_for_an_unknown_Device_fails_with_device_not_found()
    {
        var error = await Assert.ThrowsAsync<NodeException>(() => _sut.EnsureAsync(Guid.NewGuid(), null, null, default));

        Assert.Equal("device_not_found", error.Code);
    }

    // Revisión: el padre se valida antes de buscar el DeviceRoot existente
    [Fact]
    public async Task The_facade_validates_the_destination_even_when_the_Device_already_has_a_DeviceRoot_in_the_Space()
    {
        var space = await PersonalOfAsync(_lucia);
        var device = _identity.AddDevice(_lucia.Id, "Móvil");
        await LinkedAsync(_handler, device);
        var existing = Assert.Single(DeviceRootsOf(device.Id));
        var file = AddFolder(RootOf(space), "nota.txt", NodeKind.File);
        var trashed = AddFolder(RootOf(space), "Vieja");
        trashed.Trash(new PrincipalRef(StoragePrincipalType.User, _lucia.Id, new UserId(_lucia.Id)), trashed.Id, Now);
        var principal = Principal(_lucia);

        Assert.Equal(new DeviceRootResult.Invalid("parent_not_folder"), await _facade.EnsureDeviceRootAsync(principal, device.Id, file.Id.Value, default));
        Assert.Equal(new DeviceRootResult.Invalid("node_in_trash"), await _facade.EnsureDeviceRootAsync(principal, device.Id, trashed.Id.Value, default));
        Assert.Equal(new DeviceRootResult.Invalid("node_not_found"), await _facade.EnsureDeviceRootAsync(principal, device.Id, Guid.NewGuid(), default));
        // device_root_nesting only applies when something is created: with a DeviceRoot already there, a valid DeviceRoot destination returns it.
        var other = AddFolder(RootOf(space), "Otro", NodeKind.DeviceRoot);
        Assert.Equal(new DeviceRootResult.Ok(existing.Id.Value), await _facade.EnsureDeviceRootAsync(principal, device.Id, other.Id.Value, default));
    }

    [Fact]
    public async Task The_facade_answers_Denied_and_audits_for_an_unknown_Device_and_device_not_active_for_a_revoked_one()
    {
        var space = await PersonalOfAsync(_lucia);
        var revoked = _identity.AddDevice(_lucia.Id, "Viejo", IdentityDeviceStatus.Revoked);
        _audit.Records.Clear();

        var unknown = await _facade.EnsureDeviceRootAsync(Principal(_lucia), Guid.NewGuid(), RootOf(space).Id.Value, default);
        var gone = await _facade.EnsureDeviceRootAsync(Principal(_lucia), revoked.Id, RootOf(space).Id.Value, default);

        Assert.IsType<DeviceRootResult.Denied>(unknown);
        Assert.Equal(StorageAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
        Assert.Equal(new DeviceRootResult.Invalid("device_not_active"), gone);
        Assert.Empty(DeviceRootsOf(revoked.Id));
    }

    [Fact]
    public async Task Reconciliation_records_a_Failed_audit_for_a_Device_that_fails_and_goes_on_with_the_rest()
    {
        await PersonalOfAsync(_lucia);
        var broken = _identity.AddDevice(_lucia.Id, "Roto");
        var fine = _identity.AddDevice(_lucia.Id, "Sano");
        _identity.OnGetDevice = id =>
        {
            if (id == broken.Id)
                throw new InvalidOperationException("boom");
        };

        var created = await _sut.ReconcileAsync(default);

        Assert.Equal(1, created);
        Assert.Empty(DeviceRootsOf(broken.Id));
        Assert.Single(DeviceRootsOf(fine.Id));
        var failed = Assert.Single(_audit.Records, r => r.Outcome == AuditOutcome.Failed);
        Assert.Equal(StorageAuditActions.DeviceRootCreated, failed.Action);
        Assert.Equal(broken.Id, failed.TargetId);
    }
}
