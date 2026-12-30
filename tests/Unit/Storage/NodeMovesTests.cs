using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Unit.Tests.Identity;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Allows everything except the (action, Node) pairs it was told to deny; records the checks in order.</summary>
internal sealed class ScriptedAuthorization : IAuthorizationService
{
    public HashSet<(string Action, Guid Node)> Denied { get; } = [];
    public List<(string Action, Guid Node)> Checked { get; } = [];

    /// <summary>The basis of an allowed (action, Node); Owner when not listed.</summary>
    public Dictionary<(string Action, Guid Node), DecisionBasis> Bases { get; } = [];

    /// <summary>Runs after each check, before the answer.</summary>
    public Action<string, Guid>? OnCheck { get; set; }

    public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct)
    {
        Checked.Add((action, nodeId));
        OnCheck?.Invoke(action, nodeId);
        return Task.FromResult<AuthorizationDecision>(Denied.Contains((action, nodeId))
            ? new AuthorizationDecision.Denied(DenialReason.NodeNotFound)
            : new AuthorizationDecision.Allowed(false) { Basis = Bases.GetValueOrDefault((action, nodeId), DecisionBasis.Owner) });
    }
}

/// <summary>Issue 0053 (storage.md 2.2, 5.2, 6.4): rename and move with fakes of every port.</summary>
public class NodeMovesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeNodeRepository _nodes = new();
    private readonly FakeSpaceRepository _spaces = new();
    private readonly NoVersions _versions = new();
    private readonly ScriptedAuthorization _authorization = new();
    private readonly FakeAuditLog _audit = new();
    private readonly CapturingStorageEvents _events = new();
    private readonly NodeMoves _sut;
    private readonly Space _space;
    private readonly Node _root;
    private readonly CurrentPrincipal _lucia = new(PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    public NodeMovesTests()
    {
        var time = new FakeTimeProvider(Now);
        (_space, _root) = AddSpace("Lucía");
        _sut = new NodeMoves(_nodes, _spaces, _versions, _versions, new FakeUsageCounters(), new FakeUnitOfWork(), new FixedStorageSettings(),
            new NodeAccessGuard(_authorization, _audit, time), _audit, _events, time);
    }

    private (Space, Node) AddSpace(string name)
    {
        var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create(name), SpaceKind.Shared, new UserId(Guid.NewGuid()), null, null, 30, Now);
        _spaces.Spaces[space.Id] = space;
        _spaces.Roots[space.Id] = root;
        _nodes.Nodes[root.Id] = root;
        return (space, root);
    }

    private Node Add(Node parent, string name, NodeKind kind = NodeKind.Folder)
    {
        var ancestors = _nodes.GetAncestorsAsync(parent.Id, default).Result.Where(a => a.Depth > 0).Select(a => a.Node).ToList();
        var node = Node.CreateChild(NodeId.New(), kind, NodeName.Create(name), parent, ancestors, 128, kind == NodeKind.DeviceRoot ? new DeviceId(Guid.NewGuid()) : null, Now);
        _nodes.Nodes[node.Id] = node;
        return node;
    }

    private static async Task<NodeException> Fails(Func<Task> action) => await Assert.ThrowsAsync<NodeException>(action);

    private Task Update(Node node, string? name = null, Node? parent = null, bool confirm = false) =>
        _sut.UpdateAsync(_lucia, node.Id.Value, new UpdateNodeCommand(name, parent?.Id.Value, confirm), "10.0.0.1", default);

    private Node Current(Node node) => _nodes.Nodes[node.Id];

    // Escenario: renombrar
    [Fact]
    public async Task Renaming_changes_only_the_name_and_audits_and_publishes()
    {
        var fotos = Add(_root, "Fotos");

        await Update(fotos, name: "Fotografías");

        Assert.Equal("Fotografías", Current(fotos).Name.Value);
        Assert.Equal(_root.Id, Current(fotos).ParentId);
        var record = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.NodeRenamed, AuditOutcome.Succeeded, fotos.Id.Value), (record.Action, record.Outcome, record.NodeId));
        Assert.Equal(("Fotos", "Fotografías"), (record.Details["oldName"], record.Details["newName"]));
        var renamed = Assert.IsType<NodeRenamed>(Assert.Single(_events.Published));
        Assert.Equal((fotos.Id.Value, "Fotos", "Fotografías"), (renamed.NodeId, renamed.OldName, renamed.NewName));
        Assert.Equal([("move", fotos.Id.Value)], _authorization.Checked);
    }

    // Escenario: mover un subárbol
    [Fact]
    public async Task Moving_changes_the_parent_and_audits_origin_and_destination()
    {
        var fotos = Add(_root, "Fotos");
        var y2026 = Add(fotos, "2026");
        var archivo = Add(_root, "Archivo");

        await Update(y2026, parent: archivo);

        Assert.Equal(archivo.Id, Current(y2026).ParentId);
        Assert.Equal("2026", Current(y2026).Name.Value);
        var record = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.NodeMoved, y2026.Id.Value), (record.Action, record.NodeId));
        Assert.Equal((fotos.Id.ToString(), archivo.Id.ToString()), (record.Details["oldParentId"], record.Details["newParentId"]));
        var moved = Assert.IsType<NodeMoved>(Assert.Single(_events.Published));
        Assert.Equal((y2026.Id.Value, fotos.Id.Value, archivo.Id.Value), (moved.NodeId, moved.OldParentId, moved.NewParentId));
        Assert.Equal([("move", y2026.Id.Value), ("write", archivo.Id.Value)], _authorization.Checked);
    }

    [Fact]
    public async Task Moving_and_renaming_at_once_audits_and_publishes_both()
    {
        var a = Add(_root, "A");
        var b = Add(_root, "B");

        await Update(a, name: "C", parent: b);

        Assert.Equal((b.Id, "C"), (Current(a).ParentId, Current(a).Name.Value));
        Assert.Equal(new[] { StorageAuditActions.NodeMoved, StorageAuditActions.NodeRenamed }.Order(), _audit.Records.Select(r => r.Action).Order());
        Assert.Equal(2, _events.Published.Count);
        Assert.Single(_nodes.Writes);
    }

    [Fact]
    public async Task A_request_that_changes_nothing_writes_audits_and_publishes_nothing()
    {
        var a = Add(_root, "A");

        await Update(a);
        await Update(a, name: "A");
        await Update(a, parent: _root);

        Assert.Empty(_nodes.Writes);
        Assert.Empty(_audit.Records);
        Assert.Empty(_events.Published);
    }

    // Escenario: colisión de nombre en el destino
    [Fact]
    public async Task A_name_taken_in_the_destination_is_name_conflict_and_nothing_changes()
    {
        var fotos = Add(_root, "Fotos");
        var y2026 = Add(fotos, "2026");
        var archivo = Add(_root, "Archivo");
        Add(archivo, "2026");

        var failure = await Fails(() => Update(y2026, parent: archivo));
        var rename = await Fails(() => Update(fotos, name: "ARCHIVO"));

        Assert.Equal(("name_conflict", "name_conflict"), (failure.Code, rename.Code));
        Assert.Equal(fotos.Id, Current(y2026).ParentId);
        Assert.Empty(_nodes.Writes);
        Assert.Empty(_audit.Records);
        Assert.Empty(_events.Published);
    }

    // Escenario: mover dentro de sí mismo
    [Fact]
    public async Task Moving_into_itself_or_into_a_descendant_is_invalid_move()
    {
        var a = Add(_root, "A");
        var b = Add(a, "B");

        Assert.Equal("invalid_move", (await Fails(() => Update(a, parent: b))).Code);
        Assert.Equal("invalid_move", (await Fails(() => Update(a, parent: a))).Code);
        Assert.Empty(_nodes.Writes);
    }

    // Escenario: mover un DeviceRoot dentro de su Espacio
    [Fact]
    public async Task A_DeviceRoot_moves_inside_its_Space_and_keeps_its_Kind_and_DeviceId()
    {
        var movil = Add(_root, "Móvil", NodeKind.DeviceRoot);
        var backups = Add(_root, "Backups");

        await Update(movil, parent: backups);

        Assert.Equal((NodeKind.DeviceRoot, movil.DeviceId, backups.Id), (Current(movil).Kind, Current(movil).DeviceId, Current(movil).ParentId));
    }

    [Fact]
    public async Task A_DeviceRoot_cannot_go_below_another_DeviceRoot_and_a_File_is_not_a_destination()
    {
        var movil = Add(_root, "Móvil", NodeKind.DeviceRoot);
        var otro = Add(_root, "Otro", NodeKind.DeviceRoot);
        var carpeta = Add(_root, "Carpeta");
        var nota = Add(_root, "nota.txt", NodeKind.File);

        Assert.Equal("device_root_nesting", (await Fails(() => Update(movil, parent: otro))).Code);
        Assert.Equal("parent_not_folder", (await Fails(() => Update(carpeta, parent: nota))).Code);
    }

    // Escenario: Nodo raíz
    [Fact]
    public async Task The_root_Node_cannot_be_renamed_or_moved()
    {
        var other = Add(_root, "A");

        Assert.Equal("root_node_immutable", (await Fails(() => Update(_root, name: "Otro"))).Code);
        Assert.Equal("root_node_immutable", (await Fails(() => Update(_root, parent: other))).Code);
        Assert.Empty(_nodes.Writes);
    }

    // Escenario: permiso denegado
    [Fact]
    public async Task Without_move_on_the_Node_the_request_is_denied_and_audited()
    {
        var fotos = Add(_root, "Fotos");
        _authorization.Denied.Add(("move", fotos.Id.Value));

        var failure = await Fails(() => Update(fotos, name: "Otro"));

        Assert.Equal("node_action_denied", failure.Code);
        var record = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.AccessDenied, AuditOutcome.Denied), (record.Action, record.Outcome));
        Assert.Equal("Fotos", Current(fotos).Name.Value);
        Assert.Empty(_events.Published);
    }

    // Escenario: sin permiso en el destino
    [Fact]
    public async Task Without_write_on_the_destination_the_move_is_denied_and_nothing_changes()
    {
        var fotos = Add(_root, "Fotos");
        var y2026 = Add(fotos, "2026");
        var archivo = Add(_root, "Archivo");
        _authorization.Denied.Add(("write", archivo.Id.Value));

        var failure = await Fails(() => Update(y2026, parent: archivo));

        Assert.Equal("node_action_denied", failure.Code);
        Assert.Equal(fotos.Id, Current(y2026).ParentId);
        Assert.Equal(StorageAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
    }

    private void MoveBehindTheScenes(Node node, Node newParent)
    {
        var n = _nodes.Nodes[node.Id];
        _nodes.Nodes[node.Id] = Node.Rehydrate(n.Id, n.SpaceId, newParent.Id, n.Kind, n.Name, n.DeviceId, n.State, n.TrashedAt, n.TrashedBy, n.TrashRootId,
            n.PurgeStartedAt, n.CreatedAt, n.UpdatedAt);
    }

    // Revisión: la decisión se toma con el ParentId releído bajo el bloqueo.
    [Fact]
    public async Task If_the_Node_was_moved_away_from_parentId_before_the_lock_it_is_moved_back_with_write_on_the_destination()
    {
        var fotos = Add(_root, "Fotos");
        var y2026 = Add(fotos, "2026");
        var otro = Add(_root, "Otro");
        _nodes.OnLock = id =>
        {
            if (id == y2026.Id)
            {
                _nodes.OnLock = null;
                MoveBehindTheScenes(y2026, otro); // another request moved it between our read and our lock
            }
        };

        await Update(y2026, parent: fotos); // the request says: it is under 'fotos' (it was, when it was read)

        Assert.Equal(fotos.Id, Current(y2026).ParentId); // never a 204 with the Node somewhere else
        Assert.Contains(("write", fotos.Id.Value), _authorization.Checked);
        var moved = Assert.IsType<NodeMoved>(Assert.Single(_events.Published));
        Assert.Equal((otro.Id.Value, fotos.Id.Value), (moved.OldParentId, moved.NewParentId));
    }

    [Fact]
    public async Task Every_attempt_authorizes_move_on_the_Node_again()
    {
        var fotos = Add(_root, "Fotos");
        var y2026 = Add(fotos, "2026");
        var otro = Add(_root, "Otro");
        _nodes.OnLock = id =>
        {
            if (id == y2026.Id)
            {
                _nodes.OnLock = null;
                MoveBehindTheScenes(y2026, otro);
            }
        };

        await Update(y2026, parent: fotos);

        Assert.Equal(2, _authorization.Checked.Count(c => c == ("move", y2026.Id.Value)));
    }

    [Fact]
    public async Task A_Node_that_moves_at_every_lock_ends_in_concurrent_update_without_writes_events_or_audit()
    {
        var fotos = Add(_root, "Fotos");
        var y2026 = Add(fotos, "2026");
        var a = Add(_root, "A");
        var b = Add(_root, "B");
        // Each attempt reads the Node (it is under 'fotos'), and at the lock somebody has moved it away; before the next read it is back.
        var reads = 0;
        var away = false;
        _nodes.OnRead = id =>
        {
            // Four reads per attempt: the one of the request, the Space before the tree lock, the row lock and the revalidation of the Space.
            if (id != y2026.Id || ++reads % 4 != 1) return;
            if (away)
            {
                away = false;
                MoveBehindTheScenes(y2026, fotos);
            }
        };
        _nodes.OnLock = id =>
        {
            if (id != y2026.Id) return;
            away = true;
            MoveBehindTheScenes(y2026, a);
        };

        var failure = await Fails(() => Update(y2026, parent: fotos));

        Assert.Equal("concurrent_update", failure.Code);
        Assert.Empty(_nodes.Writes);
        Assert.Empty(_events.Published);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task If_the_Node_already_sits_under_parentId_when_the_lock_is_taken_nothing_is_moved()
    {
        var fotos = Add(_root, "Fotos");
        var y2026 = Add(fotos, "2026");
        var archivo = Add(_root, "Archivo");
        _nodes.OnLock = id =>
        {
            if (id == y2026.Id)
            {
                _nodes.OnLock = null;
                MoveBehindTheScenes(y2026, archivo); // another request already did what this one asks
            }
        };

        await Update(y2026, parent: archivo);

        Assert.Equal(archivo.Id, Current(y2026).ParentId);
        Assert.Empty(_events.Published);
        Assert.Empty(_nodes.Writes);
    }

    // Escenario: mover a una carpeta con política más estricta
    [Fact]
    public async Task A_stricter_policy_at_the_destination_asks_for_confirmation_with_the_affected_Versions()
    {
        var fotos = Add(_root, "Fotos");
        var archivo = Add(_root, "Archivo");
        _versions.Nearest = node => node == archivo.Id ? VersioningPolicy.Create(true, 3, null) : null;
        _versions.Candidates = 5;

        var failure = await Fails(() => Update(fotos, parent: archivo));

        Assert.Equal("confirmation_required", failure.Code);
        Assert.Equal(5, failure.Extensions!["affectedVersions"]);
        Assert.Equal(VersioningPolicy.Create(true, 3, null), _versions.CountedWith);
        Assert.Equal(_root.Id, Current(fotos).ParentId);
        Assert.Empty(_audit.Records);

        await Update(fotos, parent: archivo, confirm: true);

        Assert.Equal(archivo.Id, Current(fotos).ParentId);
    }

    [Fact]
    public async Task A_destination_that_keeps_at_least_as_much_history_needs_no_confirmation()
    {
        var fotos = Add(_root, "Fotos");
        var archivo = Add(_root, "Archivo");
        _versions.Nearest = node => node == archivo.Id ? VersioningPolicy.Create(true, 50, null) : null;
        _versions.Candidates = 5;

        await Update(fotos, parent: archivo);

        Assert.Equal(archivo.Id, Current(fotos).ParentId);
        Assert.Null(_versions.CountedWith);
    }

    [Fact]
    public async Task A_moved_Node_with_its_own_override_needs_no_confirmation_and_counts_nothing()
    {
        var fotos = Add(_root, "Fotos");
        var archivo = Add(_root, "Archivo");
        _versions.Nearest = node => node == archivo.Id ? VersioningPolicy.Create(true, 3, null) : null;
        _versions.Own = node => node == fotos.Id
            ? new NodeVersioningOverride(fotos.Id, VersioningPolicy.Create(true, 50, null), Now, PrincipalRef.ForUser(new UserId(Guid.NewGuid())))
            : null;
        _versions.Candidates = 5;

        await Update(fotos, parent: archivo);

        Assert.Equal(archivo.Id, Current(fotos).ParentId);
        Assert.Null(_versions.CountedWith);
    }

    // Escenario: validaciones
    [Fact]
    public async Task Missing_Nodes_trashed_Nodes_invalid_names_and_depth_are_reported()
    {
        var a = Add(_root, "A");
        var b = Add(_root, "B");
        var trashed = Add(_root, "Papelera");
        _nodes.Nodes[trashed.Id].Trash(new PrincipalRef(DeviceCloud.Storage.Domain.PrincipalType.User, Guid.NewGuid(), new UserId(Guid.NewGuid())), trashed.Id, Now);

        Assert.Equal("node_not_found", (await Fails(() => _sut.UpdateAsync(_lucia, Guid.NewGuid(), new UpdateNodeCommand("x", null), null, default))).Code);
        Assert.Equal("node_not_found", (await Fails(() => _sut.UpdateAsync(_lucia, a.Id.Value, new UpdateNodeCommand(null, Guid.NewGuid()), null, default))).Code);
        Assert.Equal("invalid_name", (await Fails(() => Update(a, name: "a/b"))).Code);
        Assert.Equal("node_in_trash", (await Fails(() => Update(a, parent: trashed))).Code);
        Assert.Equal("node_in_trash", (await Fails(() => Update(trashed, name: "Otra"))).Code);

        var deep = _root;
        for (var i = 0; i < 128; i++)
            deep = Add(deep, $"d{i}");
        Assert.Equal("max_depth_exceeded", (await Fails(() => Update(b, parent: deep))).Code);
    }

    [Fact]
    public async Task Unknown_Nodes_are_node_not_found_before_any_authorization()
    {
        await Fails(() => _sut.UpdateAsync(_lucia, Guid.NewGuid(), new UpdateNodeCommand("x", null), null, default));

        Assert.Empty(_authorization.Checked);
        Assert.Empty(_audit.Records);
    }

    private NodeMoves SutOn(IStorageUnitOfWork uow)
    {
        var time = new FakeTimeProvider(Now);
        return new(_nodes, _spaces, _versions, _versions, new FakeUsageCounters(), uow, new FixedStorageSettings(),
            new NodeAccessGuard(_authorization, _audit, time), _audit, _events, time);
    }

    [Fact]
    public async Task A_cancellation_after_the_commit_of_a_move_still_succeeds_audits_and_publishes()
    {
        var fotos = Add(_root, "Fotos");
        var archivo = Add(_root, "Archivo");
        var uow = new CancellingUnitOfWork(new FakeUnitOfWork());

        await SutOn(uow).UpdateAsync(_lucia, fotos.Id.Value, new UpdateNodeCommand("Old", archivo.Id.Value, false), null, uow.Token);

        Assert.Equal(archivo.Id, Current(fotos).ParentId);
        Assert.Equal([StorageAuditActions.NodeMoved, StorageAuditActions.NodeRenamed], _audit.Records.Select(r => r.Action));
        Assert.Equal([typeof(NodeMoved), typeof(NodeRenamed)], _events.Published.Select(e => e.GetType()));
    }

    [Fact]
    public async Task A_cancellation_before_the_commit_of_a_move_leaves_nothing()
    {
        var fotos = Add(_root, "Fotos");
        var archivo = Add(_root, "Archivo");
        var uow = new CancellingUnitOfWork(new FakeUnitOfWork(), beforeCommit: true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SutOn(uow).UpdateAsync(_lucia, fotos.Id.Value, new UpdateNodeCommand(null, archivo.Id.Value, false), null, uow.Token));

        Assert.Equal(_root.Id, Current(fotos).ParentId);
        Assert.Empty(_audit.Records);
        Assert.Empty(_events.Published);
    }
}
