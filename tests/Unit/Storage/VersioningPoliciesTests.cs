using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Application.Versions;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Overrides kept in memory with the real inheritance rule (nearest ancestor by the fake tree); counts Versions with a configurable answer.</summary>
internal sealed class FakeOverrideStore(FakeNodeRepository nodes) : INodeVersioningOverrideRepository, IFileVersionRepository
{
    public Task LockIdempotencyKeyAsync(string key, CancellationToken ct) => Task.CompletedTask;
    public Task<IdempotentVersion?> FindByIdempotencyKeyAsync(string key, CancellationToken ct) => Task.FromResult<IdempotentVersion?>(null);
    public Dictionary<NodeId, NodeVersioningOverride> Stored { get; } = [];
    public int Candidates { get; set; }
    public List<(NodeId Root, VersioningPolicy Policy)> Counted { get; } = [];
    public int Writes { get; private set; }

    public Task<NodeVersioningOverride?> GetAsync(NodeId node, CancellationToken ct) => Task.FromResult(Stored.GetValueOrDefault(node));

    public async Task<NodeVersioningOverride?> FindNearestOverrideAsync(NodeId node, CancellationToken ct) =>
        (await nodes.GetAncestorsAsync(node, ct)).OrderBy(a => a.Depth).Select(a => Stored.GetValueOrDefault(a.Node.Id)).FirstOrDefault(o => o is not null);

    public async Task<VersioningPolicy?> FindNearestAsync(NodeId node, CancellationToken ct) => (await FindNearestOverrideAsync(node, ct))?.Policy;

    public Task SetAsync(NodeVersioningOverride value, CancellationToken ct)
    {
        Writes++;
        Stored[value.NodeId] = value;
        return Task.CompletedTask;
    }

    public Task RemoveAsync(NodeId node, CancellationToken ct)
    {
        Writes++;
        Stored.Remove(node);
        return Task.CompletedTask;
    }

    public Task<bool> TryDeleteAsync(FileVersionId id, CancellationToken ct) => throw new NotSupportedException();

    public Task<IReadOnlyList<RetentionCandidate>> ListRetentionCandidatesAsync(DateTimeOffset now, int batch, NodeId? afterFile, CancellationToken ct) => throw new NotSupportedException();

    public Task<int> CountRetentionCandidatesAsync(NodeId subtreeRoot, VersioningPolicy policy, DateTimeOffset now, CancellationToken ct)
    {
        Counted.Add((subtreeRoot, policy));
        return Task.FromResult(Candidates);
    }

    public Task<FileVersion?> GetAsync(FileVersionId id, CancellationToken ct) => throw new NotSupportedException();
    public Task<FileVersion?> GetCurrentAsync(NodeId file, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyDictionary<NodeId, FileVersion>> GetCurrentManyAsync(IReadOnlyCollection<NodeId> nodes, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<FileVersion>> ListAsync(NodeId file, CancellationToken ct) => throw new NotSupportedException();
    public Task AddAsync(FileVersion version, CancellationToken ct) => throw new NotSupportedException();
    public Task UpdateAsync(FileVersion version, CancellationToken ct) => throw new NotSupportedException();
    public Task DeleteAsync(FileVersionId id, CancellationToken ct) => throw new NotSupportedException();
}

/// <summary>Issue 0059 (storage.md 2.5, 5.2, 6.4): versioning policy of a Space and overrides per folder, with fakes of every port.</summary>
public class VersioningPoliciesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeNodeRepository _nodes = new();
    private readonly FakeSpaceRepository _spaces = new();
    private readonly FakeOverrideStore _store;
    private readonly ScriptedAuthorization _authorization = new();
    private readonly FakeAuditLog _audit = new();
    private readonly VersioningPolicies _sut;
    private readonly Space _space;
    private readonly Node _root;
    private readonly CurrentPrincipal _lucia = new(PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    public VersioningPoliciesTests()
    {
        var time = new FakeTimeProvider(Now);
        _store = new FakeOverrideStore(_nodes);
        (_space, _root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Lucía"), SpaceKind.Shared, new UserId(_lucia.UserId), null, null, 30, Now);
        _spaces.Spaces[_space.Id] = _space;
        _spaces.Roots[_space.Id] = _root;
        _nodes.Nodes[_root.Id] = _root;
        _sut = new VersioningPolicies(_nodes, _spaces, _store, _store, new FakeUnitOfWork(), new FixedStorageSettings(), new NodeAccessGuard(_authorization, _audit, time), FakeReadQueries.AllowAll, _audit, time);
    }

    private Node Add(Node parent, string name, NodeKind kind = NodeKind.Folder)
    {
        var ancestors = _nodes.GetAncestorsAsync(parent.Id, default).Result.Where(a => a.Depth > 0).Select(a => a.Node).ToList();
        var node = Node.CreateChild(NodeId.New(), kind, NodeName.Create(name), parent, ancestors, 128, kind == NodeKind.DeviceRoot ? new DeviceId(Guid.NewGuid()) : null, Now);
        _nodes.Nodes[node.Id] = node;
        return node;
    }

    private static async Task<NodeException> Fails(Func<Task> action) => await Assert.ThrowsAsync<NodeException>(action);

    private Task SetOverride(Node node, bool enabled = true, int? versions = 3, int? days = 30, bool confirm = false) =>
        _sut.SetOverrideAsync(_lucia, node.Id.Value, new SetVersioningCommand(enabled, versions, days, confirm), "10.0.0.1", default);

    private Task SetSpace(bool enabled = true, int? versions = 10, int? days = 90, bool confirm = false) =>
        _sut.SetSpaceAsync(_lucia, _space.Id.Value, new SetVersioningCommand(enabled, versions, days, confirm), "10.0.0.1", default);

    private void Give(Node node, VersioningPolicy policy) =>
        _store.Stored[node.Id] = new NodeVersioningOverride(node.Id, policy, Now, PrincipalRef.ForUser(new UserId(_lucia.UserId)));

    // Escenario: override en una carpeta
    [Fact]
    public async Task A_stricter_override_with_confirm_is_stored_inherited_by_the_subtree_and_audited()
    {
        var fotos = Add(_root, "Fotos");
        var year = Add(fotos, "2026");

        await SetOverride(fotos, versions: 3, days: 30, confirm: true);

        var view = await _sut.GetOverrideAsync(_lucia, year.Id.Value, "10.0.0.1", default);
        Assert.Null(view.Override); // the subfolder has none of its own
        Assert.Equal(new VersioningView(true, 3, 30), view.Effective);
        Assert.Equal(fotos.Id.Value, view.InheritedFromNodeId);
        var record = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.VersioningOverrideSet, AuditOutcome.Succeeded, fotos.Id.Value), (record.Action, record.Outcome, record.NodeId));
        Assert.Equal("3", record.Details["maxVersions"]);
        Assert.Equal("10", record.Details["previousMaxVersions"]);
    }

    [Fact]
    public async Task The_override_of_the_node_itself_is_returned_and_a_node_without_one_inherits_the_Space()
    {
        var fotos = Add(_root, "Fotos");
        await SetOverride(fotos, versions: 3, days: 30, confirm: true);

        var own = await _sut.GetOverrideAsync(_lucia, fotos.Id.Value, null, default);
        var space = await _sut.GetOverrideAsync(_lucia, _root.Id.Value, null, default);

        Assert.Equal(new VersioningView(true, 3, 30), own.Override);
        Assert.Equal(fotos.Id.Value, own.InheritedFromNodeId);
        Assert.Null(space.Override);
        Assert.Equal(new VersioningView(true, 10, 90), space.Effective);
        Assert.Null(space.InheritedFromNodeId);
    }

    [Fact]
    public async Task A_less_strict_override_needs_no_confirmation()
    {
        var fotos = Add(_root, "Fotos");

        await SetOverride(fotos, versions: 50, days: null);

        Assert.Equal(50, _store.Stored[fotos.Id].Policy.MaxVersions);
        Assert.Empty(_store.Counted); // nothing is counted when nothing is stricter
    }

    [Fact]
    public async Task An_override_replaces_the_whole_policy_of_the_Space()
    {
        var fotos = Add(_root, "Fotos");

        await SetOverride(fotos, versions: 20, days: null);

        var view = await _sut.GetOverrideAsync(_lucia, fotos.Id.Value, null, default);
        Assert.Equal(new VersioningView(true, 20, null), view.Effective); // the 90 days of the Space do not leak in
    }

    // Escenario: endurecer sin confirmación
    [Fact]
    public async Task A_stricter_override_without_confirm_answers_confirmation_required_with_the_count_of_the_new_policy_and_changes_nothing()
    {
        var fotos = Add(_root, "Fotos");
        _store.Candidates = 5;

        var error = await Fails(() => SetOverride(fotos, versions: 3, days: 30));

        Assert.Equal(NodeErrorCodes.ConfirmationRequired, error.Code);
        Assert.Equal(5, error.Extensions!["affectedVersions"]);
        var (root, policy) = Assert.Single(_store.Counted);
        Assert.Equal(fotos.Id, root);
        Assert.Equal((true, 3, 30), (policy.Enabled, policy.MaxVersions, policy.MaxAgeDays)); // what the NEW policy purges, as in 0053
        Assert.Empty(_store.Stored);
        Assert.Equal(0, _store.Writes);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task A_stricter_override_asks_for_confirmation_even_when_it_would_purge_nothing()
    {
        var fotos = Add(_root, "Fotos");
        _store.Candidates = 0;

        var error = await Fails(() => SetOverride(fotos, enabled: false, versions: null, days: null));

        Assert.Equal(NodeErrorCodes.ConfirmationRequired, error.Code);
        Assert.Equal(0, error.Extensions!["affectedVersions"]);
    }

    [Fact]
    public async Task Tightening_an_existing_override_compares_with_it_not_with_the_Space()
    {
        var fotos = Add(_root, "Fotos");
        Give(fotos, VersioningPolicy.Create(true, 3, 30));

        await SetOverride(fotos, versions: 5, days: 60); // looser than the override (5 > 3, 60 > 30)

        Assert.Equal(5, _store.Stored[fotos.Id].Policy.MaxVersions);
        var error = await Fails(() => SetOverride(fotos, versions: 2, days: 60));
        Assert.Equal(NodeErrorCodes.ConfirmationRequired, error.Code);
    }

    [Fact]
    public async Task Setting_the_same_override_again_writes_and_audits_nothing()
    {
        var fotos = Add(_root, "Fotos");
        await SetOverride(fotos, versions: 3, days: 30, confirm: true);
        _audit.Records.Clear();

        await SetOverride(fotos, versions: 3, days: 30);

        Assert.Equal(1, _store.Writes);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task A_DeviceRoot_can_carry_an_override()
    {
        var phone = Add(_root, "Móvil", NodeKind.DeviceRoot);

        await SetOverride(phone, versions: 50, days: null);

        Assert.True(_store.Stored.ContainsKey(phone.Id));
    }

    // Escenario: desactivar el versionado del Espacio
    [Fact]
    public async Task Disabling_versioning_of_the_Space_with_confirm_stores_it_and_audits()
    {
        await SetSpace(enabled: false, versions: null, days: null, confirm: true);

        Assert.False(_spaces.Spaces[_space.Id].Versioning.Enabled);
        Assert.Equal(1, _spaces.Updates);
        var record = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.SpaceVersioningChanged, AuditOutcome.Succeeded, _root.Id.Value), (record.Action, record.Outcome, record.NodeId));
        Assert.Equal(_space.Id.Value, record.TargetId);
        Assert.Equal(("true", "false"), (record.Details["previousEnabled"], record.Details["enabled"]));
    }

    [Fact]
    public async Task Disabling_versioning_of_the_Space_without_confirm_answers_confirmation_required_and_changes_nothing()
    {
        _store.Candidates = 12;

        var error = await Fails(() => SetSpace(enabled: false, versions: null, days: null));

        Assert.Equal(NodeErrorCodes.ConfirmationRequired, error.Code);
        Assert.Equal(12, error.Extensions!["affectedVersions"]);
        Assert.True(_spaces.Spaces[_space.Id].Versioning.Enabled);
        Assert.Equal(0, _spaces.Updates);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task A_stricter_Space_policy_counts_nothing_when_the_root_has_its_own_override()
    {
        Give(_root, VersioningPolicy.Create(true, 100, null)); // the Space's policy then reaches nobody
        _store.Candidates = 99;

        var error = await Fails(() => SetSpace(versions: 2));

        Assert.Equal(0, error.Extensions!["affectedVersions"]);
        Assert.Empty(_store.Counted);
    }

    [Fact]
    public async Task A_looser_Space_policy_needs_no_confirmation()
    {
        await SetSpace(versions: 100, days: 365);

        Assert.Equal(100, _spaces.Spaces[_space.Id].Versioning.MaxVersions);
    }

    [Fact]
    public async Task The_same_Space_policy_again_writes_and_audits_nothing()
    {
        await SetSpace(versions: 10, days: 90);

        Assert.Equal(0, _spaces.Updates);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task A_Space_that_does_not_exist_is_space_not_found_and_one_being_deleted_is_space_deleting()
    {
        var missing = await Fails(() => _sut.SetSpaceAsync(_lucia, Guid.NewGuid(), new SetVersioningCommand(true, 5, 5, true), null, default));
        Assert.Equal("space_not_found", missing.Code);

        _spaces.Spaces[_space.Id] = Space.Rehydrate(_space.Id, _space.Name, _space.Kind, _space.OwnerUserId, null, _space.RootNodeId, null, 30,
            _space.Versioning, SpaceState.Deleting, null, Now, Now);
        var deleting = await Fails(() => SetSpace(versions: 5, confirm: true));
        Assert.Equal("space_deleting", deleting.Code);
    }

    [Fact]
    public async Task A_concurrent_change_of_the_Space_row_is_not_swallowed()
    {
        _spaces.UpdateFault = _ => new StorageConcurrencyException("changed by another writer");

        await Assert.ThrowsAsync<StorageConcurrencyException>(() => SetSpace(versions: 100));
    }

    // Escenario: quitar el override
    [Fact]
    public async Task Removing_the_override_makes_the_folder_inherit_the_Space_policy_and_audits()
    {
        var fotos = Add(_root, "Fotos");
        Give(fotos, VersioningPolicy.Create(true, 3, 30)); // the Space's 10/90 keeps more: no confirmation

        await _sut.RemoveOverrideAsync(_lucia, fotos.Id.Value, false, "10.0.0.1", default);

        Assert.Empty(_store.Stored);
        var view = await _sut.GetOverrideAsync(_lucia, fotos.Id.Value, null, default);
        Assert.Equal(new VersioningView(true, 10, 90), view.Effective);
        Assert.Null(view.InheritedFromNodeId);
        Assert.Equal(StorageAuditActions.VersioningOverrideRemoved, Assert.Single(_audit.Records).Action);
    }

    [Fact]
    public async Task Removing_an_override_that_makes_the_subtree_stricter_needs_confirmation_and_counts_with_the_inherited_policy()
    {
        var fotos = Add(_root, "Fotos");
        Give(fotos, VersioningPolicy.Create(true, 50, null));
        _store.Candidates = 7;

        var error = await Fails(() => _sut.RemoveOverrideAsync(_lucia, fotos.Id.Value, false, null, default));

        Assert.Equal((NodeErrorCodes.ConfirmationRequired, 7), (error.Code, error.Extensions!["affectedVersions"]));
        Assert.Equal(VersioningPolicy.Default, Assert.Single(_store.Counted).Policy);
        Assert.True(_store.Stored.ContainsKey(fotos.Id));

        await _sut.RemoveOverrideAsync(_lucia, fotos.Id.Value, true, null, default);
        Assert.Empty(_store.Stored);
    }

    [Fact]
    public async Task Removing_the_override_compares_with_the_nearest_ancestor_not_with_the_Space()
    {
        var fotos = Add(_root, "Fotos");
        var year = Add(fotos, "2026");
        Give(fotos, VersioningPolicy.Create(true, 3, 30));
        Give(year, VersioningPolicy.Create(true, 2, 30)); // inherits 3/30 once removed: looser, so no confirmation

        await _sut.RemoveOverrideAsync(_lucia, year.Id.Value, false, null, default);

        Assert.False(_store.Stored.ContainsKey(year.Id));
        Assert.True(_store.Stored.ContainsKey(fotos.Id));
    }

    [Fact]
    public async Task Removing_an_override_that_does_not_exist_is_a_no_op()
    {
        var fotos = Add(_root, "Fotos");

        await _sut.RemoveOverrideAsync(_lucia, fotos.Id.Value, false, null, default);

        Assert.Equal(0, _store.Writes);
        Assert.Empty(_audit.Records);
    }

    // Escenario: override en un fichero
    [Fact]
    public async Task An_override_on_a_File_is_not_a_folder_for_every_operation()
    {
        var file = Add(_root, "doc.txt", NodeKind.File);

        Assert.Equal("not_a_folder", (await Fails(() => SetOverride(file, confirm: true))).Code);
        Assert.Equal("not_a_folder", (await Fails(() => _sut.GetOverrideAsync(_lucia, file.Id.Value, null, default))).Code);
        Assert.Equal("not_a_folder", (await Fails(() => _sut.RemoveOverrideAsync(_lucia, file.Id.Value, true, null, default))).Code);
        Assert.Empty(_store.Stored);
    }

    // Escenario: política inválida
    [Theory]
    [InlineData(0, 30)]
    [InlineData(1001, 30)]
    [InlineData(3, 0)]
    [InlineData(3, 3651)]
    public async Task A_policy_out_of_range_is_invalid_policy_for_a_folder_and_for_the_Space(int versions, int days)
    {
        var fotos = Add(_root, "Fotos");

        Assert.Equal("invalid_policy", (await Fails(() => SetOverride(fotos, versions: versions, days: days, confirm: true))).Code);
        Assert.Equal("invalid_policy", (await Fails(() => SetSpace(versions: versions, days: days, confirm: true))).Code);
        Assert.Empty(_store.Stored);
        Assert.Equal(0, _spaces.Updates);
    }

    [Fact]
    public async Task A_Node_that_does_not_exist_is_node_not_found()
    {
        var error = await Fails(() => _sut.GetOverrideAsync(_lucia, Guid.NewGuid(), null, default));

        Assert.Equal(NodeErrorCodes.NodeNotFound, error.Code);
    }

    [Fact]
    public async Task A_folder_in_the_trash_cannot_get_an_override()
    {
        var fotos = Add(_root, "Fotos");
        _nodes.Nodes[fotos.Id].Trash(PrincipalRef.ForUser(new UserId(_lucia.UserId)), fotos.Id, Now);

        var error = await Fails(() => SetOverride(fotos, versions: 50, days: null));

        Assert.Equal(StorageErrorCodes.NodeInTrash, error.Code);
        Assert.Empty(_store.Stored);
    }

    // Escenario: permiso denegado
    [Fact]
    public async Task Changing_a_policy_needs_admin_on_the_Node_and_a_denial_is_audited()
    {
        var fotos = Add(_root, "Fotos");
        _authorization.Denied.Add((NodeActions.Admin, fotos.Id.Value));
        _authorization.Denied.Add((NodeActions.Admin, _root.Id.Value));

        var set = await Fails(() => SetOverride(fotos, versions: 50, days: null));
        var remove = await Fails(() => _sut.RemoveOverrideAsync(_lucia, fotos.Id.Value, true, null, default));
        var space = await Fails(() => SetSpace(versions: 100));

        Assert.All([set, remove, space], e => Assert.Equal(StorageAuthorizationErrorCodes.NodeActionDenied, e.Code));
        Assert.Equal(3, _audit.Records.Count(r => r.Action == StorageAuditActions.AccessDenied && r.Outcome == AuditOutcome.Denied));
        Assert.Empty(_store.Stored);
        Assert.Equal(0, _spaces.Updates);
    }

    [Fact]
    public async Task Reading_the_override_needs_read_not_admin()
    {
        var fotos = Add(_root, "Fotos");
        _authorization.Denied.Add((NodeActions.Admin, fotos.Id.Value));

        await _sut.GetOverrideAsync(_lucia, fotos.Id.Value, null, default);
        Assert.Contains((NodeActions.Read, fotos.Id.Value), _authorization.Checked);

        _authorization.Denied.Add((NodeActions.Read, fotos.Id.Value));
        var error = await Fails(() => _sut.GetOverrideAsync(_lucia, fotos.Id.Value, null, default));
        Assert.Equal(StorageAuthorizationErrorCodes.NodeActionDenied, error.Code);
    }

    [Fact]
    public async Task The_permission_is_checked_before_the_kind_and_the_policy()
    {
        var file = Add(_root, "doc.txt", NodeKind.File);
        _authorization.Denied.Add((NodeActions.Admin, file.Id.Value));

        var error = await Fails(() => SetOverride(file, versions: 0));

        Assert.Equal(StorageAuthorizationErrorCodes.NodeActionDenied, error.Code);
    }

    [Fact]
    public async Task A_missing_enabled_is_decided_after_existence_and_permission()
    {
        var missing = await Fails(() => _sut.SetOverrideAsync(_lucia, Guid.NewGuid(), new SetVersioningCommand(null, 3, 30), null, default));
        Assert.Equal("node_not_found", missing.Code);

        var fotos = Add(_root, "Fotos");
        _authorization.Denied.Add((NodeActions.Admin, fotos.Id.Value));
        var denied = await Fails(() => _sut.SetOverrideAsync(_lucia, fotos.Id.Value, new SetVersioningCommand(null, 3, 30), null, default));
        Assert.Equal(StorageAuthorizationErrorCodes.NodeActionDenied, denied.Code);
        Assert.Contains(_audit.Records, r => r.Action == StorageAuditActions.AccessDenied && r.Outcome == AuditOutcome.Denied);

        _authorization.Denied.Clear();
        var invalid = await Fails(() => _sut.SetOverrideAsync(_lucia, fotos.Id.Value, new SetVersioningCommand(null, 3, 30), null, default));
        Assert.Equal("invalid_policy", invalid.Code);
        var space = await Fails(() => _sut.SetSpaceAsync(_lucia, _space.Id.Value, new SetVersioningCommand(null, 3, 30), null, default));
        Assert.Equal("invalid_policy", space.Code);
    }

    [Fact]
    public async Task Overrides_cannot_be_set_or_removed_in_a_Space_that_is_being_deleted()
    {
        var fotos = Add(_root, "Fotos");
        await _sut.SetOverrideAsync(_lucia, fotos.Id.Value, new SetVersioningCommand(true, 50, null, true), null, default);
        _audit.Records.Clear();
        var writes = _store.Writes;
        _spaces.Spaces[_space.Id] = Space.Rehydrate(_space.Id, _space.Name, _space.Kind, _space.OwnerUserId, null, _space.RootNodeId, null, 30,
            _space.Versioning, SpaceState.Deleting, null, Now, Now);

        var set = await Fails(() => _sut.SetOverrideAsync(_lucia, fotos.Id.Value, new SetVersioningCommand(true, 5, 5, true), null, default));
        var remove = await Fails(() => _sut.RemoveOverrideAsync(_lucia, fotos.Id.Value, true, null, default));

        Assert.All([set, remove], e => Assert.Equal("space_deleting", e.Code));
        Assert.Equal(writes, _store.Writes);
        Assert.Empty(_audit.Records);
    }
}
