using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0061 (storage.md 6.4, 6.7): send to the trash, list it and restore, with fakes of every port.</summary>
public class NodeTrashTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeNodeRepository _nodes = new();
    private readonly FakeSpaceRepository _spaces = new();
    private readonly ScriptedAuthorization _authorization = new();
    private readonly FakeAuditLog _audit = new();
    private readonly CapturingStorageEvents _events = new();
    private readonly NodeTrash _sut;
    private readonly Space _space;
    private readonly Node _root;
    private readonly CurrentPrincipal _lucia = new(PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    public NodeTrashTests()
    {
        var time = new FakeTimeProvider(Now);
        var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Lucía"), SpaceKind.Shared, new UserId(Guid.NewGuid()), null, null, 30, Now);
        (_space, _root) = (space, root);
        _spaces.Spaces[space.Id] = space;
        _spaces.Roots[space.Id] = root;
        _nodes.Nodes[root.Id] = root;
        _sut = new NodeTrash(_nodes, _spaces, new FakeUnitOfWork(), new FixedStorageSettings(), new NodeAccessGuard(_authorization, _audit, time),
            _authorization, FakeReadQueries.AllowAll, new FakeCursorProtector(), _audit, _events, time);
    }

    private Node Add(Node parent, string name, NodeKind kind = NodeKind.Folder)
    {
        var ancestors = _nodes.GetAncestorsAsync(parent.Id, default).Result.Where(a => a.Depth > 0).Select(a => a.Node).ToList();
        var node = Node.CreateChild(NodeId.New(), kind, NodeName.Create(name), parent, ancestors, 128, kind == NodeKind.DeviceRoot ? new DeviceId(Guid.NewGuid()) : null, Now);
        _nodes.Nodes[node.Id] = node;
        return node;
    }

    private static async Task<NodeException> Fails(Func<Task> action) => await Assert.ThrowsAsync<NodeException>(action);

    private Task<TrashedNode> Trash(Node node) => _sut.TrashAsync(_lucia, node.Id.Value, "10.0.0.1", default);
    private Task Restore(Node node, string? newName = null) => _sut.RestoreAsync(_lucia, node.Id.Value, newName, "10.0.0.1", default);
    private Node Current(Node node) => _nodes.Nodes[node.Id];

    private (Node Fotos, Node Year, Node[] Files) FotosWithThreeFiles()
    {
        var fotos = Add(_root, "Fotos");
        var year = Add(fotos, "2026");
        return (fotos, year, [Add(year, "a.jpg", NodeKind.File), Add(year, "b.jpg", NodeKind.File), Add(year, "c.jpg", NodeKind.File)]);
    }

    // Escenario: enviar una carpeta a la papelera
    [Fact]
    public async Task Trashing_a_folder_marks_the_subtree_with_one_trash_root_and_reports_its_expiry()
    {
        var (fotos, year, files) = FotosWithThreeFiles();

        var result = await Trash(fotos);

        Assert.Equal((fotos.Id.Value, 5, Now.AddDays(30)), (result.TrashRootId, result.NodeCount, result.ExpiresAt));
        foreach (var node in new[] { fotos, year }.Concat(files))
        {
            Assert.Equal(NodeState.Trashed, Current(node).State);
            Assert.Equal(fotos.Id, Current(node).TrashRootId);
        }
        Assert.Equal(NodeState.Active, Current(_root).State);
    }

    [Fact]
    public async Task Trashing_takes_the_tree_lock_then_the_subtree_and_marks_after_them()
    {
        var (fotos, _, _) = FotosWithThreeFiles();

        await Trash(fotos);

        Assert.Equal(["tree", $"subtree:{fotos.Id.Value:D}"], _nodes.Locks);
        Assert.Equal("trash Fotos", _nodes.Writes.Last());
        Assert.Equal([(NodeActions.Delete, fotos.Id.Value)], _authorization.Checked);
    }

    [Fact]
    public async Task Trashing_audits_and_publishes_after_the_change()
    {
        var (fotos, _, _) = FotosWithThreeFiles();

        await Trash(fotos);

        var record = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.NodeTrashed, AuditOutcome.Succeeded, fotos.Id.Value), (record.Action, record.Outcome, record.NodeId));
        var published = Assert.IsType<NodeTrashed>(Assert.Single(_events.Published));
        Assert.Equal((fotos.Id.Value, _space.Id.Value, 5), (published.TrashRootId, published.SpaceId, published.NodeCount));
    }

    // Escenario: permiso denegado
    [Fact]
    public async Task Trashing_without_delete_is_denied_and_changes_nothing()
    {
        var fotos = Add(_root, "Fotos");
        _authorization.Denied.Add((NodeActions.Delete, fotos.Id.Value));

        var error = await Fails(() => Trash(fotos));

        Assert.Equal("node_action_denied", error.Code);
        Assert.Equal(NodeState.Active, Current(fotos).State);
        Assert.Equal(StorageAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
        Assert.Empty(_events.Published);
    }

    // Escenario: Nodo raíz
    [Fact]
    public async Task Trashing_the_root_of_a_space_is_root_node_immutable()
    {
        var error = await Fails(() => Trash(_root));

        Assert.Equal("root_node_immutable", error.Code);
        Assert.Equal(NodeState.Active, Current(_root).State);
    }

    [Fact]
    public async Task Trashing_a_node_already_in_the_trash_is_node_in_trash()
    {
        var fotos = Add(_root, "Fotos");
        await Trash(fotos);

        var error = await Fails(() => Trash(fotos));

        Assert.Equal("node_in_trash", error.Code);
    }

    [Fact]
    public async Task Trashing_an_unknown_node_is_not_found()
    {
        var error = await Fails(() => _sut.TrashAsync(_lucia, Guid.NewGuid(), null, default));

        Assert.Equal("node_not_found", error.Code);
    }

    [Fact]
    public async Task A_subtree_trashed_before_keeps_its_own_trash_root()
    {
        var a = Add(_root, "A");
        var b = Add(a, "B");
        await Trash(b);

        var result = await Trash(a);

        Assert.Equal(1, result.NodeCount); // B was trashed before: it is not counted nor re-marked
        Assert.Equal(b.Id, Current(b).TrashRootId);
        Assert.Equal(a.Id, Current(a).TrashRootId);
    }

    // Escenario: el nombre queda libre (dominio: un Nodo en la papelera no bloquea nombres)
    [Fact]
    public async Task A_trashed_node_does_not_hold_its_name()
    {
        var fotos = Add(_root, "Fotos");
        await Trash(fotos);

        Assert.Null(await _nodes.FindActiveChildAsync(_root.Id, fotos.Name.NormalizedName, default));
    }

    // ListTrash
    [Fact]
    public async Task Listing_shows_only_trash_roots_with_original_path_author_size_and_expiry()
    {
        var (fotos, year, _) = FotosWithThreeFiles();
        await Trash(year);
        await Trash(fotos);

        var page = await _sut.ListAsync(_lucia, _space.Id.Value, null, null, default);

        var entry = Assert.Single(page.Items, i => i.NodeId == fotos.Id.Value);
        Assert.Equal(2, page.Items.Count);
        Assert.Equal(("Fotos", "folder", "/Fotos", Now, Now.AddDays(30)), (entry.Name, entry.Kind, entry.OriginalPath, entry.TrashedAt, entry.ExpiresAt));
        Assert.Equal(("user", _lucia.UserId), (entry.TrashedBy!.Type, entry.TrashedBy.UserId));
        var nested = Assert.Single(page.Items, i => i.NodeId == year.Id.Value);
        Assert.Equal("/Fotos/2026", nested.OriginalPath);
    }

    [Fact]
    public async Task Listing_reads_the_details_of_all_entries_in_one_call()
    {
        for (var i = 0; i < 5; i++)
            await Trash(Add(_root, $"Carpeta {i}"));

        var page = await _sut.ListAsync(_lucia, _space.Id.Value, null, null, default);

        Assert.Equal(5, page.Items.Count);
        Assert.Equal([5], _nodes.DescribeCalls);
        Assert.Equal(1, _nodes.TrashPages);
    }

    [Fact]
    public async Task Listing_hides_the_entries_the_principal_cannot_read_without_saying_so()
    {
        var visible = Add(_root, "Visible");
        var secret = Add(_root, "Secreta");
        await Trash(visible);
        await Trash(secret);
        _authorization.Denied.Add((NodeActions.Read, secret.Id.Value));
        _audit.Records.Clear();

        var page = await _sut.ListAsync(_lucia, _space.Id.Value, null, null, default);

        Assert.Equal([visible.Id.Value], page.Items.Select(i => i.NodeId));
        Assert.Empty(_audit.Records); // a hidden entry is not an access denied: nothing to tell the caller or the log
    }

    [Fact]
    public async Task Listing_pages_with_a_cursor()
    {
        for (var i = 0; i < 3; i++)
            await Trash(Add(_root, $"C{i}"));

        var first = await _sut.ListAsync(_lucia, _space.Id.Value, 2, null, default);
        var second = await _sut.ListAsync(_lucia, _space.Id.Value, 2, first.NextCursor, default);

        Assert.Equal(2, first.Items.Count);
        Assert.NotNull(first.NextCursor);
        Assert.Single(second.Items);
        Assert.Null(second.NextCursor);
    }

    [Fact]
    public async Task Listing_an_unknown_space_is_not_found_and_a_zero_limit_is_invalid()
    {
        Assert.Equal("space_not_found", (await Fails(() => _sut.ListAsync(_lucia, Guid.NewGuid(), null, null, default))).Code);
        Assert.Equal("invalid_limit", (await Fails(() => _sut.ListAsync(_lucia, _space.Id.Value, 0, null, default))).Code);
        Assert.Equal("invalid_cursor", (await Fails(() => _sut.ListAsync(_lucia, _space.Id.Value, null, "no es un cursor", default))).Code);
    }

    // Revisión: un cursor manipulado es invalid_cursor (400), nunca una excepción del repositorio (500)
    [Theory]
    [InlineData("eA")] // "x": no separator
    [InlineData("MXxubw")] // "1|no": the id is not a Guid
    [InlineData("LTV8MDAwMDAwMDAtMDAwMC0wMDAwLTAwMDAtMDAwMDAwMDAwMDAw")] // "-5|0000...": negative ticks
    [InlineData("OTk5OTk5OTk5OTk5OTk5OTk5OTl8MDAwMDAwMDAtMDAwMC0wMDAwLTAwMDAtMDAwMDAwMDAwMDAw")] // ticks beyond DateTime.MaxValue
    public async Task A_cursor_that_is_not_what_the_listing_issued_is_invalid_cursor(string cursor)
    {
        Add(_root, "A");

        var error = await Fails(() => _sut.ListAsync(_lucia, _space.Id.Value, null, cursor, default));

        Assert.Equal("invalid_cursor", error.Code);
    }

    // Escenario: restaurar
    [Fact]
    public async Task Restoring_brings_back_the_subtree_audits_and_publishes()
    {
        var (fotos, year, files) = FotosWithThreeFiles();
        await Trash(fotos);
        _audit.Records.Clear();
        _events.Published.Clear();

        await Restore(fotos);

        foreach (var node in new[] { fotos, year }.Concat(files))
        {
            Assert.Equal(NodeState.Active, Current(node).State);
            Assert.Null(Current(node).TrashRootId);
        }
        var record = Assert.Single(_audit.Records, r => r.Action == StorageAuditActions.NodeRestored);
        Assert.Equal((AuditOutcome.Succeeded, fotos.Id.Value), (record.Outcome, record.NodeId));
        var restored = Assert.IsType<NodeRestored>(Assert.Single(_events.Published));
        Assert.Equal((fotos.Id.Value, _space.Id.Value, 5), (restored.TrashRootId, restored.SpaceId, restored.NodeCount));
    }

    [Fact]
    public async Task Restoring_checks_restore_on_the_node_and_write_on_the_original_parent_then_locks_in_order()
    {
        var fotos = Add(_root, "Fotos");
        await Trash(fotos);
        _authorization.Checked.Clear();
        _nodes.Locks.Clear();

        await Restore(fotos);

        Assert.Equal([(NodeActions.Restore, fotos.Id.Value), (NodeActions.Write, _root.Id.Value)], _authorization.Checked);
        Assert.Equal(["tree", $"subtree:{fotos.Id.Value:D}"], _nodes.Locks);
    }

    [Theory]
    [InlineData(NodeActions.Restore, false)]
    [InlineData(NodeActions.Write, true)]
    public async Task Restoring_without_the_permission_is_denied_and_nothing_changes(string action, bool onParent)
    {
        var fotos = Add(_root, "Fotos");
        await Trash(fotos);
        _authorization.Denied.Add((action, onParent ? _root.Id.Value : fotos.Id.Value));

        var error = await Fails(() => Restore(fotos));

        Assert.Equal("node_action_denied", error.Code);
        Assert.Equal(NodeState.Trashed, Current(fotos).State);
    }

    // Escenario: restaurar con el nombre ocupado
    [Fact]
    public async Task Restoring_over_an_active_name_is_name_conflict_and_with_new_name_it_works()
    {
        var fotos = Add(_root, "Fotos");
        await Trash(fotos);
        Add(_root, "Fotos");

        var error = await Fails(() => Restore(fotos));
        Assert.Equal("name_conflict", error.Code);
        Assert.Equal(NodeState.Trashed, Current(fotos).State);

        await Restore(fotos, "Fotos (restaurada)");

        Assert.Equal(("Fotos (restaurada)", NodeState.Active), (Current(fotos).Name.Value, Current(fotos).State));
    }

    [Fact]
    public async Task Restoring_with_an_invalid_new_name_is_invalid_name()
    {
        var fotos = Add(_root, "Fotos");
        await Trash(fotos);

        var error = await Fails(() => Restore(fotos, "a/b"));

        Assert.Equal("invalid_name", error.Code);
        Assert.Equal(NodeState.Trashed, Current(fotos).State);
    }

    // Escenario: padre en la papelera
    [Fact]
    public async Task Restoring_under_a_parent_in_the_trash_is_parent_in_trash()
    {
        var a = Add(_root, "A");
        var b = Add(a, "B");
        await Trash(b);
        await Trash(a);

        var error = await Fails(() => Restore(b));

        Assert.Equal("parent_in_trash", error.Code);
        Assert.Equal(NodeState.Trashed, Current(b).State);
    }

    // Escenario: restaurar un elemento que no es raíz de papelera
    [Fact]
    public async Task Restoring_a_descendant_of_a_trash_root_is_not_a_trash_root()
    {
        var (fotos, _, files) = FotosWithThreeFiles();
        await Trash(fotos);

        var error = await Fails(() => Restore(files[0]));

        Assert.Equal("not_a_trash_root", error.Code);
        Assert.Equal(NodeState.Trashed, Current(files[0]).State);
    }

    [Fact]
    public async Task Restoring_an_active_node_is_not_in_trash_and_an_unknown_one_is_not_found()
    {
        var fotos = Add(_root, "Fotos");

        Assert.Equal("not_in_trash", (await Fails(() => Restore(fotos))).Code);
        Assert.Equal("node_not_found", (await Fails(() => _sut.RestoreAsync(_lucia, Guid.NewGuid(), null, null, default))).Code);
    }

    // Revisión: un Nodo cuya purga ya empezó no se restaura (purge_in_progress), ni se toca nada
    [Fact]
    public async Task Restoring_a_node_whose_purge_has_started_is_purge_in_progress_and_changes_nothing()
    {
        var fotos = Add(_root, "Fotos");
        await Trash(fotos);
        var trashed = Current(fotos);
        _nodes.Nodes[fotos.Id] = Node.Rehydrate(trashed.Id, trashed.SpaceId, trashed.ParentId, trashed.Kind, trashed.Name, trashed.DeviceId, trashed.State,
            trashed.TrashedAt, trashed.TrashedBy, trashed.TrashRootId, Now, trashed.CreatedAt, trashed.UpdatedAt);

        var error = await Fails(() => Restore(fotos));

        Assert.Equal("purge_in_progress", error.Code);
        Assert.Equal(NodeState.Trashed, Current(fotos).State);
        Assert.DoesNotContain(_nodes.Writes, w => w.StartsWith("restore", StringComparison.Ordinal));
    }

    // Escenario: restaurar un DeviceRoot duplicado
    [Fact]
    public async Task Restoring_a_device_root_whose_device_has_another_active_one_is_device_root_conflict()
    {
        var first = Add(_root, "Portátil", NodeKind.DeviceRoot);
        await Trash(first);
        var other = Node.CreateChild(NodeId.New(), NodeKind.DeviceRoot, NodeName.Create("Portátil 2"), _root, [], 128, first.DeviceId, Now);
        _nodes.Nodes[other.Id] = other;
        _nodes.ActiveDeviceRoots[(_space.Id, first.DeviceId!.Value)] = other;

        var error = await Fails(() => Restore(first));

        Assert.Equal("device_root_conflict", error.Code);
        Assert.Equal(NodeState.Trashed, Current(first).State);
        Assert.DoesNotContain(_nodes.Writes, w => w.StartsWith("restore", StringComparison.Ordinal));
    }

    private NodeTrash SutOn(IStorageUnitOfWork uow) => new(_nodes, _spaces, uow, new FixedStorageSettings(),
        new NodeAccessGuard(_authorization, _audit, new FakeTimeProvider(Now)), _authorization, FakeReadQueries.AllowAll, new FakeCursorProtector(), _audit, _events, new FakeTimeProvider(Now));

    [Fact]
    public async Task A_cancellation_after_the_commit_of_a_trash_still_succeeds_audits_and_publishes()
    {
        var (fotos, _, _) = FotosWithThreeFiles();
        var uow = new CancellingUnitOfWork(new FakeUnitOfWork());

        var result = await SutOn(uow).TrashAsync(_lucia, fotos.Id.Value, null, uow.Token);

        Assert.Equal(5, result.NodeCount);
        Assert.Single(_audit.Records, r => r.Action == StorageAuditActions.NodeTrashed);
        Assert.IsType<NodeTrashed>(Assert.Single(_events.Published));
    }

    [Fact]
    public async Task A_cancellation_before_the_commit_of_a_trash_leaves_nothing()
    {
        var (fotos, _, _) = FotosWithThreeFiles();
        var uow = new CancellingUnitOfWork(new FakeUnitOfWork(), beforeCommit: true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SutOn(uow).TrashAsync(_lucia, fotos.Id.Value, null, uow.Token));

        Assert.Equal(NodeState.Active, Current(fotos).State);
        Assert.Empty(_audit.Records);
        Assert.Empty(_events.Published);
    }

    [Fact]
    public async Task A_cancellation_after_the_commit_of_a_restore_from_the_trash_still_audits_and_publishes()
    {
        var (fotos, _, _) = FotosWithThreeFiles();
        await Trash(fotos);
        _audit.Records.Clear();
        _events.Published.Clear();
        var uow = new CancellingUnitOfWork(new FakeUnitOfWork());

        await SutOn(uow).RestoreAsync(_lucia, fotos.Id.Value, null, null, uow.Token);

        Assert.Single(_audit.Records, r => r.Action == StorageAuditActions.NodeRestored);
        Assert.IsType<NodeRestored>(Assert.Single(_events.Published));
    }
}
