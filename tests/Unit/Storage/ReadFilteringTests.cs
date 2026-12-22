using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Application.Versions;
using DeviceCloud.Storage.Domain;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0139: listings, breadcrumbs and paths only show what the principal can read (storage.md 12.2).</summary>
public sealed class ReadFilteringTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeSpaceRepository _spaces = new();
    private readonly FakeNodeRepository _nodes = new();
    private readonly FakeAuditLog _audit = new();
    private readonly FakeReadQueries _authorization = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly Space _space;
    private readonly Node _root;
    private readonly CurrentPrincipal _pablo = User();

    public ReadFilteringTests()
    {
        (_space, _root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Familia"), SpaceKind.Shared, new UserId(Guid.NewGuid()), null, null, 30, Now);
        _spaces.Spaces[_space.Id] = _space;
        _spaces.Roots[_space.Id] = _root;
        _nodes.Nodes[_root.Id] = _root;
    }

    private static CurrentPrincipal User()
    {
        var id = Guid.NewGuid();
        return new(PrincipalType.User, id, id, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);
    }

    private NodeUseCases Sut(StorageSettingsSnapshot? settings = null)
    {
        var none = new NoVersions();
        return new(_nodes, _spaces, none, none, new FakeUnitOfWork(), new FixedStorageSettings(settings),
            new NodeAccessGuard(_authorization, _audit, _time), _authorization, new FakeCursorProtector(), _audit, new CapturingStorageEvents(), _time);
    }

    private NodeTrash Trash() => new(_nodes, _spaces, new FakeUnitOfWork(), new FixedStorageSettings(),
        new NodeAccessGuard(_authorization, _audit, _time), _authorization, _authorization, new FakeCursorProtector(), _audit, new CapturingStorageEvents(), _time);

    private Node Add(Node parent, string name)
    {
        var ancestors = _nodes.GetAncestorsAsync(parent.Id, default).Result.Where(a => a.Depth > 0).Select(a => a.Node).ToList();
        var node = Node.CreateChild(NodeId.New(), NodeKind.Folder, NodeName.Create(name), parent, ancestors, 128, null, Now);
        _nodes.Nodes[node.Id] = node;
        return node;
    }

    private void Hide(params Node[] nodes) => _authorization.Unreadable.UnionWith(nodes.Select(n => n.Id.Value));

    private async Task<List<string>> AllNames(NodeUseCases sut, int limit)
    {
        var names = new List<string>();
        string? cursor = null;
        do
        {
            var page = await sut.ListChildrenAsync(_pablo, _root.Id.Value, limit, cursor, null, default);
            names.AddRange(page.Items.Select(i => i.Name));
            cursor = page.NextCursor;
        } while (cursor is not null);
        return names;
    }

    // Escenario: los hijos sin read no aparecen
    [Fact]
    public async Task A_child_without_read_is_not_listed()
    {
        Add(_root, "Fotos");
        Hide(Add(_root, "Privado"));
        Add(_root, "Recetas");

        var page = await Sut().ListChildrenAsync(_pablo, _root.Id.Value, null, null, null, default);

        Assert.Equal(["Fotos", "Recetas"], page.Items.Select(i => i.Name));
        Assert.Null(page.NextCursor);
    }

    // Escenario: el propietario ve todo sin evaluar hijo a hijo
    [Theory]
    [InlineData(DecisionBasis.Owner, 0)]
    [InlineData(DecisionBasis.Superadmin, 0)]
    [InlineData(DecisionBasis.AdminAssignment, 0)]
    [InlineData(DecisionBasis.Acl, 2)]
    public async Task A_basis_that_covers_the_Space_skips_the_evaluation_of_each_child(DecisionBasis basis, int evaluated)
    {
        _authorization.Basis = basis;
        Add(_root, "Fotos");
        Add(_root, "Privado");

        var page = await Sut().ListChildrenAsync(_pablo, _root.Id.Value, null, null, null, default);

        Assert.Equal(2, page.Items.Count);
        Assert.Equal(evaluated, _authorization.Evaluated.Count);
    }

    // Escenario: página incompleta por el filtrado
    [Fact]
    public async Task A_request_examines_at_most_ListFilterMaxScan_candidates_and_the_next_page_goes_on_from_there()
    {
        for (var i = 0; i < 800; i++)
        {
            var child = Add(_root, $"f{i:000}");
            if (i < 795)
                Hide(child);
        }
        var sut = Sut(new StorageSettingsSnapshot { ListFilterMaxScan = 500 });

        var first = await sut.ListChildrenAsync(_pablo, _root.Id.Value, 100, null, null, default);

        Assert.Empty(first.Items);
        Assert.NotNull(first.NextCursor);
        Assert.Equal(500, _authorization.Evaluated.Count);
        var second = await sut.ListChildrenAsync(_pablo, _root.Id.Value, 100, first.NextCursor, null, default);
        Assert.Equal(["f795", "f796", "f797", "f798", "f799"], second.Items.Select(i => i.Name));
        Assert.Null(second.NextCursor);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Pages_are_filled_up_to_the_limit_without_repeating_or_skipping_children(int limit)
    {
        for (var i = 0; i < 20; i++)
        {
            var child = Add(_root, $"f{i:00}");
            if (i % 3 == 0)
                Hide(child);
        }

        var first = await Sut().ListChildrenAsync(_pablo, _root.Id.Value, limit, null, null, default);
        var all = await AllNames(Sut(), limit);

        Assert.Equal(limit, first.Items.Count);
        Assert.Equal(Enumerable.Range(0, 20).Where(i => i % 3 != 0).Select(i => $"f{i:00}"), all);
    }

    // Escenario: el cursor es del usuario y de la consulta
    [Fact]
    public async Task A_cursor_of_another_user_or_folder_is_invalid()
    {
        var folder = Add(_root, "a");
        Add(_root, "b");
        var cursor = (await Sut().ListChildrenAsync(_pablo, _root.Id.Value, 1, null, null, default)).NextCursor;

        var otherUser = await Assert.ThrowsAsync<NodeException>(() => Sut().ListChildrenAsync(User(), _root.Id.Value, 1, cursor, null, default));
        var otherFolder = await Assert.ThrowsAsync<NodeException>(() => Sut().ListChildrenAsync(_pablo, folder.Id.Value, 1, cursor, null, default));

        Assert.Equal((NodeErrorCodes.InvalidCursor, NodeErrorCodes.InvalidCursor), (otherUser.Code, otherFolder.Code));
    }

    // Escenario: migas recortadas. Chain Familia/a/b/c/d; "h" is a hidden segment.
    [Theory]
    [InlineData("", "Familia,a,b,c,d", true)]
    [InlineData("a", "Familia,h,b,c,d", true)]
    [InlineData("a,b", "Familia,h,c,d", true)]
    [InlineData("Familia,a,b", "h,c,d", true)]
    [InlineData("c", "Familia,a,b,h,d", false)]
    [InlineData("Familia,b", "h,a,h,c,d", true)]
    [InlineData("Familia,a,b,c", "h,d", false)]
    public async Task Each_run_of_unreadable_ancestors_is_one_hidden_segment(string hidden, string expected, bool parentVisible)
    {
        var chain = new List<Node> { _root };
        foreach (var name in new[] { "a", "b", "c", "d" })
            chain.Add(Add(chain[^1], name));
        Hide(chain.Where(n => hidden.Split(',').Contains(n.Name.Value)).ToArray());

        // A basis that covers the Space does not spare the ancestors: a Token or a Device with a subtree scope has it too.
        _authorization.Basis = DecisionBasis.Owner;
        var view = await Sut().GetAsync(_pablo, chain[^1].Id.Value, null, default);

        Assert.Equal(expected, string.Join(',', view.Path.Select(p => p.IsHidden ? "h" : p.Name)));
        Assert.All(view.Path.Where(p => p.IsHidden), p => Assert.Equal((null, null), (p.Id, p.Name)));
        Assert.Equal(parentVisible ? chain[^2].Id.Value : null, view.ParentId);
    }

    // An assignment or the superadmin covers the Space: evaluating the ancestors would only audit accesses that did not happen.
    [Theory]
    [InlineData(DecisionBasis.Superadmin)]
    [InlineData(DecisionBasis.AdminAssignment)]
    public async Task A_basis_that_covers_the_Space_names_the_ancestors_without_evaluating_them(DecisionBasis basis)
    {
        var folder = Add(Add(_root, "a"), "b");
        _authorization.Basis = basis;

        var view = await Sut().GetAsync(_pablo, folder.Id.Value, null, default);

        Assert.Equal(3, view.Path.Count);
        Assert.DoesNotContain(view.Path, p => p.IsHidden);
        Assert.Empty(_authorization.Evaluated);
    }

    [Fact]
    public async Task The_node_a_policy_is_inherited_from_is_not_named_if_it_cannot_be_read()
    {
        var parent = Add(_root, "a");
        var child = Add(parent, "b");
        var store = new FakeOverrideStore(_nodes);
        store.Stored[parent.Id] = new NodeVersioningOverride(parent.Id, VersioningPolicy.Create(true, 3, 30), Now, PrincipalRef.ForUser(new UserId(_pablo.UserId)));
        var none = new NoVersions { NearestOverride = _ => store.Stored[parent.Id] };
        var guard = new NodeAccessGuard(_authorization, _audit, _time);
        var nodes = new NodeUseCases(_nodes, _spaces, none, none, new FakeUnitOfWork(), new FixedStorageSettings(), guard, _authorization,
            new FakeCursorProtector(), _audit, new CapturingStorageEvents(), _time);
        var policies = new VersioningPolicies(_nodes, _spaces, store, store, new FakeUnitOfWork(), new FixedStorageSettings(), guard, _authorization, _audit, _time);
        Hide(parent);

        var view = await nodes.GetAsync(_pablo, child.Id.Value, null, default);
        var versioning = await policies.GetOverrideAsync(_pablo, child.Id.Value, null, default);

        Assert.Equal(((Guid?)null, 3), (view.InheritedFromNodeId, view.EffectiveVersioning.MaxVersions));
        Assert.Equal(((Guid?)null, 3), (versioning.InheritedFromNodeId, versioning.Effective.MaxVersions));
    }

    // Escenario: la papelera no revela nombres de antepasados sin read
    [Fact]
    public async Task The_original_path_of_a_trash_entry_hides_each_run_of_unreadable_ancestors()
    {
        var a = Add(_root, "Viajes");
        var b = Add(a, "Secreto");
        var c = Add(b, "2024");
        var d = Add(c, "Sub");
        var target = Add(d, "foto");
        await Trash().TrashAsync(_pablo, target.Id.Value, null, default);
        Hide(a, b, d);

        var page = await Trash().ListAsync(_pablo, _space.Id.Value, null, null, default);

        Assert.Equal("/…/2024/…/foto", Assert.Single(page.Items).OriginalPath);
    }
}
