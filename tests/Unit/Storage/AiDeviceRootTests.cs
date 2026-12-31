using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Confirmations;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity; 
using Xunit;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Q159 (a): an AI neither creates, moves nor renames in the copy of a Device (mcp.md 4).</summary>
public class AiDeviceRootTests
{
    private const string Refused = "device_root_read_only_for_ai";
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeNodeRepository _nodes = new();
    private readonly FakeSpaceRepository _spaces = new();
    private readonly NoVersions _versions = new();
    private readonly ScriptedAuthorization _authorization = new();
    private readonly FakeAuditLog _audit = new();
    private readonly CapturingStorageEvents _events = new();
    private readonly NodeMoves _moves;
    private readonly NodeUseCases _useCases;
    private readonly MoveNodeApproval _operation;
    private readonly Node _root;
    private readonly Node _phone;
    private readonly Node _camera;
    private readonly Node _docs;
    private readonly Node _other;
    private readonly Guid _userId = Guid.NewGuid();

    public AiDeviceRootTests()
    {
        var time = new FakeTimeProvider(Now);
        var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Familia"), SpaceKind.Shared, new UserId(_userId), null, null, 30, Now);
        _spaces.Spaces[space.Id] = space;
        _spaces.Roots[space.Id] = root;
        _nodes.Nodes[root.Id] = root;
        _root = root;
        _phone = Add(root, "Móvil", NodeKind.DeviceRoot);
        _camera = Add(_phone, "Cámara");
        _docs = Add(root, "Docs");
        _other = Add(root, "Otros");
        var guard = new NodeAccessGuard(_authorization, _audit, time);
        _moves = new NodeMoves(_nodes, _spaces, _versions, _versions, new FakeUsageCounters(), new FakeUnitOfWork(), new FixedStorageSettings(),
            guard, _audit, _events, time);
        _useCases = new NodeUseCases(_nodes, _spaces, _versions, _versions, new FakeUnitOfWork(), new FixedStorageSettings(), guard,
            FakeReadQueries.AllowAll, new FakeCursorProtector(), _audit, _events, time);
        var reads = new StorageApprovalOperationsTests.FileCounter(_nodes);
        _operation = new MoveNodeApproval(new DescribeApprovalTargets(_nodes, _spaces, new FakeVersions(), reads, guard, FakeReadQueries.AllowAll), _moves, _nodes,
            new NobodyNew(), new SharingDeltaSettings());
    }

    private Node Add(Node parent, string name, NodeKind kind = NodeKind.Folder)
    {
        var ancestors = _nodes.GetAncestorsAsync(parent.Id, default).Result.Where(a => a.Depth > 0).Select(a => a.Node).ToList();
        var node = Node.CreateChild(NodeId.New(), kind, NodeName.Create(name), parent, ancestors, 128, kind == NodeKind.DeviceRoot ? new DeviceId(Guid.NewGuid()) : null, Now);
        _nodes.Nodes[node.Id] = node;
        return node;
    }

    private void Reparent(Node node, Node newParent)
    {
        var n = _nodes.Nodes[node.Id];
        _nodes.Nodes[node.Id] = Node.Rehydrate(n.Id, n.SpaceId, newParent.Id, n.Kind, n.Name, n.DeviceId, n.State, n.TrashedAt, n.TrashedBy, n.TrashRootId,
            n.PurgeStartedAt, n.CreatedAt, n.UpdatedAt);
    }

    private CurrentPrincipal Ai(bool oauth) => oauth
        ? new(PrincipalType.User, _userId, _userId, GlobalRole.User, null, Guid.NewGuid(), SessionKind.OAuthClient)
        : new(PrincipalType.Token, Guid.NewGuid(), _userId, GlobalRole.User, null, null, null);

    private CurrentPrincipal Person => new(PrincipalType.User, _userId, _userId, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    private static async Task<string> Fails(Func<Task> action) => (await Assert.ThrowsAsync<NodeException>(action)).Code;

    private static JsonElement Parameters(Node node, Node? destination, string? name)
    {
        var values = new Dictionary<string, object> { ["nodeId"] = node.Id.Value };
        if (destination is not null)
            values["newParentId"] = destination.Id.Value;
        if (name is not null)
            values["newName"] = name;
        return JsonSerializer.SerializeToElement(values);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_AI_creates_no_folder_in_a_DeviceRoot_and_a_person_does(bool oauth)
    {
        Assert.Equal(Refused, await Fails(() => _useCases.CreateFolderAsync(Ai(oauth), _phone.Id.Value, "Nueva", null, default)));
        Assert.Equal(Refused, await Fails(() => _useCases.CreateFolderAsync(Ai(oauth), _camera.Id.Value, "Nueva", null, default)));
        Assert.DoesNotContain(_nodes.Nodes.Values, n => n.Name.Value == "Nueva");

        await _useCases.CreateFolderAsync(Ai(oauth), _docs.Id.Value, "De la IA", null, default);
        await _useCases.CreateFolderAsync(Person, _camera.Id.Value, "Nueva", null, default);
    }

    [Fact]
    public async Task A_destination_put_in_a_DeviceRoot_before_the_lock_gets_no_folder_from_an_AI()
    {
        // It moves once authorized: only the check of the insert transaction can see it.
        _authorization.OnCheck = (_, _) => Reparent(_docs, _phone);

        Assert.Equal(Refused, await Fails(() => _useCases.CreateFolderAsync(Ai(false), _docs.Id.Value, "Nueva", null, default)));
        Assert.DoesNotContain(_nodes.Nodes.Values, n => n.Name.Value == "Nueva");
    }

    [Theory]
    [InlineData("rename inside")]
    [InlineData("move within")]
    [InlineData("move out")]
    [InlineData("rename the DeviceRoot")]
    [InlineData("move the DeviceRoot")]
    [InlineData("into the DeviceRoot")]
    [InlineData("into its folder")]
    public async Task An_AI_move_or_rename_touching_a_DeviceRoot_is_refused_asked_direct_and_approved(string what)
    {
        var inside = Add(_camera, "Viaje");
        var (node, destination, name) = what switch
        {
            "rename inside" => (inside, (Node?)null, (string?)"Otro"),
            "move within" => (inside, _phone, null),
            "move out" => (inside, _docs, null),
            "rename the DeviceRoot" => (_phone, null, "Otro"),
            "move the DeviceRoot" => (_phone, _docs, null),
            "into the DeviceRoot" => (_other, _phone, null),
            _ => (_other, _camera, null),
        };
        var parameters = Parameters(node, destination, name);

        foreach (var ai in new[] { Ai(false), Ai(true) })
        {
            Assert.Equal(Refused, Assert.IsType<ConfirmationPreview.Rejected>(await _operation.PreviewAsync(ai, parameters, default)).Code);
            Assert.Equal(Refused, Assert.IsType<ApprovalPreparation.Rejected>(await _operation.PrepareAsync(ai, parameters, default)).Code);
            Assert.Equal(Refused, await Fails(() => _operation.MoveWithoutAskingAsync(ai, node.Id.Value, destination?.Id.Value, name, default)));
        }

        Assert.Equal(Refused, Assert.IsType<ApprovalExecution.Failed>(await _operation.ExecuteAsync(Person, parameters, default)).Code);
        Assert.Empty(_nodes.Writes);
    }

    [Fact]
    public async Task A_Node_the_AI_cannot_read_stays_node_not_found()
    {
        _authorization.Denied.Add(("move", _camera.Id.Value));
        _authorization.Denied.Add(("read", _camera.Id.Value));

        var parameters = Parameters(_camera, null, "Otro");

        Assert.Equal("node_not_found", Assert.IsType<ApprovalPreparation.Rejected>(await _operation.PrepareAsync(Ai(false), parameters, default)).Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_destination_that_enters_a_DeviceRoot_after_the_request_is_refused_on_approval(bool becomes)
    {
        var parameters = Parameters(_other, _docs, null);
        Assert.IsType<ApprovalPreparation.Ok>(await _operation.PrepareAsync(Ai(false), parameters, default));

        if (becomes)
        {
            var d = _nodes.Nodes[_docs.Id];
            _nodes.Nodes[d.Id] = Node.Rehydrate(d.Id, d.SpaceId, d.ParentId, NodeKind.DeviceRoot, d.Name, new DeviceId(Guid.NewGuid()), d.State, null, null, null,
                null, d.CreatedAt, d.UpdatedAt);
        }
        else
        {
            Reparent(_docs, _camera);
        }

        Assert.Equal(Refused, Assert.IsType<ApprovalExecution.Failed>(await _operation.ExecuteAsync(Person, parameters, default)).Code);
        Assert.Empty(_nodes.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_move_is_decided_again_under_the_lock(bool rename)
    {
        var parameters = rename ? Parameters(_other, null, "Otro") : Parameters(_other, _docs, null);
        _nodes.OnLock = _ =>
        {
            _nodes.OnLock = null;
            Reparent(rename ? _other : _docs, _camera);
        };

        Assert.Equal(Refused, Assert.IsType<ApprovalExecution.Failed>(await _operation.ExecuteAsync(Person, parameters, default)).Code);
        Assert.Empty(_nodes.Writes);
    }

    [Fact]
    public async Task A_person_still_moves_and_renames_in_a_DeviceRoot_from_the_PWA()
    {
        var inside = Add(_camera, "Viaje");

        await _moves.UpdateAsync(Person, inside.Id.Value, new UpdateNodeCommand("Otro", _phone.Id.Value), null, default);
        await _moves.UpdateAsync(Person, _other.Id.Value, new UpdateNodeCommand(null, _camera.Id.Value), null, default);

        Assert.Equal((_phone.Id, "Otro"), (_nodes.Nodes[inside.Id].ParentId, _nodes.Nodes[inside.Id].Name.Value));
        Assert.Equal(_camera.Id, _nodes.Nodes[_other.Id].ParentId);
    }

    private sealed class NobodyNew : DeviceCloud.Authorization.Contracts.IAuthorizationQueries
    {
        public Task<DeviceCloud.Authorization.Contracts.NewReadersResult> GetNewReadersAsync(Guid nodeId, Guid destParentId, int maxCandidates, CancellationToken ct) =>
            Task.FromResult(new DeviceCloud.Authorization.Contracts.NewReadersResult([], false));

        public Task<IReadOnlySet<string>> GetEffectiveActionsAsync(CurrentPrincipal principal, Guid nodeId, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, DeviceCloud.Authorization.Contracts.AuthorizationDecision>> AuthorizeManyAsync(CurrentPrincipal principal, string action,
            IReadOnlyCollection<Guid> nodeIds, CancellationToken ct) => throw new NotSupportedException();
    }
}
