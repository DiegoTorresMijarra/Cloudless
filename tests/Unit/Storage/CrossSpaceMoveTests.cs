using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0143 (storage.md 12.1): the domain rules of a move between Spaces.</summary>
public class CrossSpaceMoveRulesTests
{
    [Theory]
    [InlineData("node is a DeviceRoot")]
    [InlineData("node is inside a DeviceRoot")]
    [InlineData("node contains a DeviceRoot")]
    [InlineData("destination is a DeviceRoot")]
    [InlineData("destination is inside a DeviceRoot")]
    public void A_DeviceRoot_never_crosses_Spaces(string shape)
    {
        var one = new TreeBuilder("One");
        var two = new TreeBuilder("Two");
        var deviceRoot = TreeBuilder.Child(one.Root, [], "Móvil", NodeKind.DeviceRoot);
        var folder = TreeBuilder.Child(one.Root, [], "F");
        var otherDevice = TreeBuilder.Child(two.Root, [], "Tablet", NodeKind.DeviceRoot);
        var inOther = TreeBuilder.Child(otherDevice, [two.Root], "G");

        var (node, sourceAncestors, target, targetAncestors, hasDeviceRoot) = shape switch
        {
            "node is a DeviceRoot" => (deviceRoot, new[] { one.Root }, two.Root, Array.Empty<Node>(), false),
            "node is inside a DeviceRoot" => (TreeBuilder.Child(deviceRoot, [one.Root], "DCIM"), [deviceRoot, one.Root], two.Root, [], false),
            "node contains a DeviceRoot" => (folder, [one.Root], two.Root, [], true),
            "destination is a DeviceRoot" => (folder, [one.Root], otherDevice, [two.Root], false),
            _ => (folder, [one.Root], inOther, [otherDevice, two.Root], false),
        };

        var failure = Assert.Throws<StorageDomainException>(() => node.MoveTo(target, targetAncestors, TreeBuilder.MaxDepth, TreeBuilder.Now, 0, hasDeviceRoot, sourceAncestors));

        Assert.Equal("device_root_cross_space_move", failure.Code);
    }

    [Fact]
    public void A_folder_moves_to_another_Space()
    {
        var one = new TreeBuilder("One");
        var two = new TreeBuilder("Two");
        var folder = TreeBuilder.Child(one.Root, [], "F");

        folder.MoveTo(two.Root, [], TreeBuilder.MaxDepth, TreeBuilder.Now, 0, false, [one.Root]);

        Assert.Equal((two.Root.Id, two.Space.Id), (folder.ParentId!.Value, folder.SpaceId));
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    public void An_admin_assignment_only_moves_between_Spaces_of_the_same_owner(bool byAssignment, bool sameOwner, bool allowed)
    {
        var source = new UserId(Guid.NewGuid());
        var target = sameOwner ? source : new UserId(Guid.NewGuid());

        var failure = Record.Exception(() => TreePolicy.EnsureMoveKeepsOwner(byAssignment, source, target));

        Assert.Equal(allowed ? null : "move_requires_superadmin", (failure as StorageDomainException)?.Code);
    }

    [Theory]
    [InlineData(30, 30, 0)]
    [InlineData(30, 60, 0)]
    [InlineData(30, 7, 3)]
    public void A_shorter_trash_in_the_destination_expires_every_trashed_Node_earlier(int source, int target, int expected) =>
        Assert.Equal(expected, TreePolicy.TrashedExpiringEarlier(source, target, 3));
}

/// <summary>Issue 0143 (storage.md 12.1): the flow of <see cref="NodeMoves"/> between Spaces, with fakes of every port.</summary>
public class CrossSpaceMoveTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeNodeRepository _nodes = new();
    private readonly FakeSpaceRepository _spaces = new();
    private readonly NoVersions _versions = new();
    private readonly ScriptedAuthorization _authorization = new();
    private readonly FakeUsageCounters _counters = new();
    private readonly FakeAuditLog _audit = new();
    private readonly CapturingStorageEvents _events = new();
    private readonly CurrentPrincipal _marta = new(PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.Admin, null, Guid.NewGuid(), SessionKind.Pwa);
    private readonly UserId _pablo = new(Guid.NewGuid());
    private readonly Space _source;
    private readonly Space _target;
    private readonly Node _sourceRoot;
    private readonly Node _targetRoot;
    private readonly Node _folder;
    private readonly Node _file;

    public CrossSpaceMoveTests()
    {
        (_source, _sourceRoot) = AddSpace("Viajes Pablo", _pablo);
        (_target, _targetRoot) = AddSpace("Pablo", _pablo);
        _folder = Add(_sourceRoot, "Viajes");
        _file = Add(_folder, "a.jpg", NodeKind.File);
        _nodes.Sizes[_file.Id] = 100;
        _counters.Used[UsageScope.ForSpace(_source.Id)] = 300;
        _counters.Used[UsageScope.ForSpace(_target.Id)] = 50;
    }

    private NodeMoves Sut(StorageSettingsSnapshot? settings = null)
    {
        var time = new FakeTimeProvider(Now);
        return new NodeMoves(_nodes, _spaces, _versions, _versions, _counters, new FakeUnitOfWork(), new FixedStorageSettings(settings),
            new NodeAccessGuard(_authorization, _audit, time), _audit, _events, time);
    }

    private (Space, Node) AddSpace(string name, UserId owner, long? quota = null)
    {
        var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create(name), SpaceKind.Shared, owner, null, quota, 30, Now);
        _spaces.Spaces[space.Id] = space;
        _spaces.Roots[space.Id] = root;
        _nodes.Nodes[root.Id] = root;
        return (space, root);
    }

    private Node Add(Node parent, string name, NodeKind kind = NodeKind.Folder)
    {
        var ancestors = _nodes.GetAncestorsAsync(parent.Id, default).Result.Where(a => a.Depth > 0).Select(a => a.Node).ToList();
        var node = Node.CreateChild(NodeId.New(), kind, NodeName.Create(name), parent, ancestors, 128, null, Now);
        _nodes.Nodes[node.Id] = node;
        return node;
    }

    private void GiveOwner(Space space, UserId owner) =>
        _spaces.Spaces[space.Id] = Space.Rehydrate(space.Id, space.Name, space.Kind, owner, space.CreatedByUserId, space.RootNodeId, space.QuotaBytes, space.TrashDays,
            space.Versioning, space.State, space.OwnerInactiveSince, space.CreatedAt, space.UpdatedAt);

    private Task Move(Node node, Node parent, NodeMoves? sut = null) =>
        (sut ?? Sut()).UpdateAsync(_marta, node.Id.Value, new UpdateNodeCommand(null, parent.Id.Value), "10.0.0.1", default);

    private async Task<NodeException> Fails(Node node, Node parent, NodeMoves? sut = null) =>
        await Assert.ThrowsAsync<NodeException>(() => Move(node, parent, sut));

    private IEnumerable<string> Denials() => _audit.Records.Where(r => r.Action == "storage.access.denied").Select(r => r.Details["action"]);

    [Fact]
    public async Task A_move_between_Spaces_authorizes_move_delete_and_write_moves_the_usage_and_audits_both_Spaces()
    {
        await Move(_folder, _targetRoot);

        Assert.Equal(new[] { ("move", _folder.Id.Value), ("delete", _folder.Id.Value), ("write", _targetRoot.Id.Value) }, _authorization.Checked);
        Assert.All(new[] { _folder, _file }, n => Assert.Equal(_target.Id, _nodes.Nodes[n.Id].SpaceId));
        Assert.Equal((200L, 150L), (_counters.Used[UsageScope.ForSpace(_source.Id)], _counters.Used[UsageScope.ForSpace(_target.Id)]));
        var moved = Assert.Single(_audit.Records, r => r.Action == "storage.node.moved");
        var movedIn = Assert.Single(_audit.Records, r => r.Action == "storage.node.moved_in");
        Assert.Equal((_source.Id.Value, _target.Id.Value), (moved.SpaceId!.Value, movedIn.SpaceId!.Value));
        Assert.Equal(("true", "2", "100"), (moved.Details["crossSpace"], moved.Details["movedNodes"], moved.Details["bytes"]));
        var @event = Assert.Single(_events.Published.OfType<NodeMoved>());
        Assert.Equal((_source.Id.Value, _target.Id.Value), (@event.OldSpaceId, @event.NewSpaceId));
    }

    [Theory]
    [InlineData("move", false, "node_action_denied")]
    [InlineData("move", true, "node_action_denied")]
    [InlineData("delete", false, null)]
    [InlineData("delete", true, "node_action_denied")]
    [InlineData("write", false, "node_action_denied")]
    [InlineData("write", true, "node_action_denied")]
    public async Task The_actions_needed_depend_on_crossing_Spaces(string denied, bool crosses, string? code)
    {
        var target = crosses ? _targetRoot : Add(_sourceRoot, "Archivo");
        _authorization.Denied.Add((denied, denied == "write" ? target.Id.Value : _folder.Id.Value));

        var failure = await Record.ExceptionAsync(() => Move(_folder, target));

        Assert.Equal(code, (failure as NodeException)?.Code);
        Assert.Equal(code is null ? [] : new[] { denied }, Denials());
        Assert.Equal(code is null, _nodes.Writes.Count > 0);
    }

    [Fact]
    public async Task Without_delete_an_unreadable_destination_answers_like_a_missing_one()
    {
        _authorization.Denied.Add(("delete", _folder.Id.Value));
        _authorization.Denied.Add(("read", _targetRoot.Id.Value));

        Assert.Equal("node_not_found", (await Fails(_folder, _targetRoot)).Code);
        Assert.Equal(new[] { "delete" }, Denials());
    }

    [Theory]
    [InlineData("move")]
    [InlineData("delete")]
    public async Task An_assignment_does_not_move_data_to_another_owner(string byAssignment)
    {
        _authorization.Bases[(byAssignment, _folder.Id.Value)] = DecisionBasis.AdminAssignment;
        GiveOwner(_target, new UserId(Guid.NewGuid()));

        Assert.Equal("move_requires_superadmin", (await Fails(_folder, _targetRoot)).Code);
        Assert.Empty(_nodes.Writes);
        Assert.Equal(new[] { "move" }, Denials());
    }

    [Fact]
    public async Task The_owners_are_compared_again_under_the_locks()
    {
        _authorization.Bases[("move", _folder.Id.Value)] = DecisionBasis.AdminAssignment;
        _nodes.OnLock = _ => GiveOwner(_target, new UserId(Guid.NewGuid()));

        Assert.Equal("move_requires_superadmin", (await Fails(_folder, _targetRoot)).Code);
        Assert.Empty(_nodes.Writes);
        Assert.Equal(new[] { "move" }, Denials());
    }

    [Fact]
    public async Task A_destination_that_changes_Space_under_the_locks_is_authorized_again_with_delete()
    {
        var target = Add(_sourceRoot, "Archivo");
        _authorization.Denied.Add(("delete", _folder.Id.Value));
        _nodes.OnLock = _ => _nodes.Nodes[target.Id] = Node.Rehydrate(target.Id, _target.Id, _targetRoot.Id, target.Kind, target.Name, null, target.State,
            null, null, null, null, target.CreatedAt, target.UpdatedAt);

        Assert.Equal("node_action_denied", (await Fails(_folder, target)).Code);
        Assert.Empty(_nodes.Writes);
        Assert.Contains(("delete", _folder.Id.Value), _authorization.Checked);
    }

    [Fact]
    public async Task The_quota_of_the_destination_Space_is_enforced()
    {
        _spaces.Spaces[_target.Id] = Space.Rehydrate(_target.Id, _target.Name, _target.Kind, _target.OwnerUserId, _target.CreatedByUserId, _target.RootNodeId, 160,
            _target.TrashDays, _target.Versioning, _target.State, null, Now, Now);
        _counters.Reserved[UsageScope.ForSpace(_target.Id)] = 20;

        var failure = await Fails(_folder, _targetRoot);

        Assert.Equal("quota_exceeded", failure.Code);
        Assert.Equal(("space", 100L, 90L), ((string)failure.Extensions!["scope"]!, (long)failure.Extensions["requiredBytes"]!, (long)failure.Extensions["availableBytes"]!));
        Assert.Empty(_nodes.Writes);
        Assert.Contains(_audit.Records, r => r.Action == "storage.quota.exceeded");
    }

    [Fact]
    public async Task More_Nodes_than_configured_is_move_too_large()
    {
        var failure = await Fails(_folder, _targetRoot, Sut(new StorageSettingsSnapshot { CrossSpaceMoveMaxNodes = 1 }));

        Assert.Equal("move_too_large", failure.Code);
        Assert.Empty(_nodes.Writes);
    }

    [Fact]
    public async Task A_tree_that_is_too_big_is_rejected_before_taking_any_lock()
    {
        var failure = await Fails(_folder, _targetRoot, Sut(new StorageSettingsSnapshot { CrossSpaceMoveMaxNodes = 1 }));

        Assert.Equal("move_too_large", failure.Code);
        Assert.Empty(_nodes.Locks);
        Assert.Empty(_nodes.Log);
    }

    [Fact]
    public async Task Who_may_not_delete_a_tree_that_is_too_big_is_told_only_that()
    {
        _authorization.Denied.Add(("delete", _folder.Id.Value));

        var failure = await Fails(_folder, _targetRoot, Sut(new StorageSettingsSnapshot { CrossSpaceMoveMaxNodes = 1 }));

        Assert.Equal("node_action_denied", failure.Code);
    }

    [Fact]
    public async Task An_assignment_to_another_owner_is_refused_before_the_size_and_without_locks()
    {
        _authorization.Bases[("move", _folder.Id.Value)] = DecisionBasis.AdminAssignment;
        GiveOwner(_target, new UserId(Guid.NewGuid()));

        var failure = await Fails(_folder, _targetRoot, Sut(new StorageSettingsSnapshot { CrossSpaceMoveMaxNodes = 1 }));

        Assert.Equal("move_requires_superadmin", failure.Code);
        Assert.Equal(new[] { "move" }, Denials());
        Assert.Empty(_nodes.Locks);
        Assert.Empty(_nodes.Log);
    }
}
