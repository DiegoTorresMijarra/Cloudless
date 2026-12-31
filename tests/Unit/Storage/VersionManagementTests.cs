using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0058 (storage.md 2.4, 5.2, 6.4), application layer (ADR-0017): restore and manual deletion of Versions with fakes of every port.</summary>
public class VersionManagementTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T09 = Now.AddHours(-1);
    private static readonly DateTimeOffset T08 = Now.AddHours(-2);

    private readonly List<string> _log = [];
    private readonly FakeNodeRepository _nodes = new();
    private readonly FakeSpaceRepository _spaces = new();
    private readonly FakeVersions _versions = new();
    private readonly FakeBlobIndex _blobs = new();
    private readonly FakeUsageCounters _counters = new();
    private readonly FakeUserQuotas _userQuotas = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly FakeAuditLog _audit = new();
    private readonly CapturingStorageEvents _events = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly Space _space;
    private readonly Node _root;
    private readonly Node _file;
    private readonly Node _other;
    private readonly Guid _lucia = Guid.NewGuid();
    private readonly Guid _pablo = Guid.NewGuid();
    private readonly FileVersion _v1;
    private readonly FileVersion _v2;

    public VersionManagementTests()
    {
        _nodes.Log = _log;
        _versions.Log = _log;
        _blobs.Log = _log;
        _counters.Log = _log;
        _uow.Counters = _counters;
        var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Lucía"), SpaceKind.Shared, new UserId(_lucia), null, null, 30, Now);
        _space = space;
        _root = root;
        _spaces.Spaces[space.Id] = space;
        _spaces.Roots[space.Id] = root;
        _nodes.Nodes[root.Id] = root;
        _file = Node.CreateChild(NodeId.New(), NodeKind.File, NodeName.Create("doc.txt"), root, [], 20, null, Now);
        _other = Node.CreateChild(NodeId.New(), NodeKind.File, NodeName.Create("other.txt"), root, [], 20, null, Now);
        _nodes.Nodes[_file.Id] = _file;
        _nodes.Nodes[_other.Id] = _other;

        // "doc.txt": V1 (100 bytes, not current) and V2 (50 bytes, current), both by "lucia".
        _v1 = Version(_file.Id, 'a', 100, T08, current: false);
        _v2 = Version(_file.Id, 'b', 50, T09, current: true);
        _versions.All.AddRange([_v1, _v2]);
        Blob('a', 100);
        Blob('b', 50);
        _counters.Used[UsageScope.ForSpace(space.Id)] = 150;
        _counters.Used[UsageScope.ForUser(new UserId(_lucia))] = 150;
        _versions.SelfAndAncestors = node => node == _file.Id ? [node, _root.Id] : [node];
        _log.Clear();
    }

    private Func<CurrentPrincipal, string, AuthorizationDecision> _decide = (_, _) => new AuthorizationDecision.Allowed(false);

    private sealed class DecidingByPrincipal(Func<CurrentPrincipal, string, AuthorizationDecision> decide) : IAuthorizationService
    {
        public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct) => Task.FromResult(decide(principal, action));
    }

    private VersionManagement Sut(IStorageUnitOfWork? uow = null) =>
        new(_nodes, _spaces, _versions, _versions, _blobs, _counters, _userQuotas, uow ?? _uow,
            new NodeAccessGuard(new DecidingByPrincipal((p, a) => _decide(p, a)), _audit, _time), _audit, _events, _time);

    private static BlobHash H(char c) => new(new string(c, 64));

    private FileVersion Version(NodeId node, char hash, long size, DateTimeOffset mtime, bool current, Guid? author = null) =>
        new(FileVersionId.New(), node, H(hash), size, mtime, mtime.AddMinutes(1), PrincipalRef.ForUser(new UserId(author ?? _lucia)), null, current, current ? null : mtime.AddHours(1));

    private void Blob(char hash, long size, long refs = 1) =>
        _blobs.Rows[H(hash)] = new BlobRecord(H(hash), size, Now, Now, refs, BlobState.Present, null, null);

    private CurrentPrincipal Lucia() => new(PrincipalType.User, _lucia, _lucia, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    private CurrentPrincipal LuciaToken() => new(PrincipalType.Token, Guid.NewGuid(), _lucia, GlobalRole.User, new TokenScope([_root.Id.Value], [NodeActions.Read, NodeActions.History]), null, null);

    private void OnlyReadAndHistoryForTokens() => _decide = (p, action) =>
        p.Type == PrincipalType.Token && action is not (NodeActions.Read or NodeActions.History)
            ? new AuthorizationDecision.Denied(DenialReason.NotPermitted)
            : new AuthorizationDecision.Allowed(false);

    private void Trash(Node node) =>
        _nodes.Nodes[node.Id] = Node.Rehydrate(node.Id, node.SpaceId, node.ParentId, node.Kind, node.Name, node.DeviceId, NodeState.Trashed, Now, PrincipalRef.ForUser(new UserId(_lucia)), node.Id, null, node.CreatedAt, node.UpdatedAt);

    private long SpaceUsed => _counters.Used.GetValueOrDefault(UsageScope.ForSpace(_space.Id));
    private long UserUsed(Guid user) => _counters.Used.GetValueOrDefault(UsageScope.ForUser(new UserId(user)));

    private static async Task<NodeException> Fails(Func<Task> action) => await Assert.ThrowsAsync<NodeException>(action);

    private void NothingChanged()
    {
        Assert.Equal([_v1, _v2], _versions.All.OrderBy(v => v.SourceMTime));
        Assert.Equal((150L, 150L), (SpaceUsed, UserUsed(_lucia)));
        Assert.Equal((1L, 1L), (_blobs.Rows[H('a')].RefCount, _blobs.Rows[H('b')].RefCount));
        Assert.Empty(_events.Published);
        Assert.DoesNotContain(_audit.Records, r => r.Action is StorageAuditActions.VersionRestored or StorageAuditActions.VersionDeleted);
    }

    // ---- RestoreVersion -----------------------------------------------------------------------------------------------------

    // Escenario: restaurar una Versión anterior
    [Fact]
    public async Task Restoring_V1_creates_V3_with_the_blob_of_V1_as_current_keeps_both_charges_the_quota_audits_and_publishes()
    {
        var restored = await Sut().RestoreAsync(Lucia(), _file.Id.Value, _v1.Id.Value, "10.0.0.5", default);

        Assert.Equal(_file.Id.Value, restored.NodeId);
        Assert.Equal(3, _versions.All.Count);
        var v3 = Assert.Single(_versions.All, v => v.Id.Value == restored.VersionId);
        Assert.True(v3.IsCurrent);
        Assert.Equal((H('a'), 100L, Now, _v1.Id), (v3.BlobHash, v3.Size, v3.SourceMTime, v3.RestoredFromVersionId));
        Assert.Equal(_lucia, v3.UploadedBy.OwnerUserId.Value);
        Assert.Contains(_versions.All, v => v.Id == _v1.Id && !v.IsCurrent);
        var v2 = Assert.Single(_versions.All, v => v.Id == _v2.Id);
        Assert.False(v2.IsCurrent);
        Assert.Equal(Now, v2.SupersededAt);
        Assert.Equal(2, _blobs.Rows[H('a')].RefCount);
        Assert.Equal(1, _blobs.Rows[H('b')].RefCount);
        Assert.Equal((250L, 250L), (SpaceUsed, UserUsed(_lucia)));

        var record = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.VersionRestored, AuditOutcome.Succeeded, _file.Id.Value, restored.VersionId), (record.Action, record.Outcome, record.NodeId, record.TargetId));
        Assert.Equal(_v1.Id.Value.ToString(), record.Details["restoredFromVersionId"]);
        Assert.Equal("10.0.0.5", record.SourceAddress);
        var created = Assert.Single(_events.Published.OfType<FileVersionCreated>());
        Assert.Equal((restored.VersionId, _file.Id.Value, _space.Id.Value, H('a').Value, 100L, true, _lucia), (created.VersionId, created.NodeId, created.SpaceId, created.BlobHash, created.Size, created.IsCurrent, created.UploadedByUserId));
        Assert.Empty(_events.Published.OfType<FileVersionPurged>());
    }

    [Fact]
    public async Task Restoring_locks_the_file_then_the_blob_then_the_counters_before_writing_the_version()
    {
        await Sut().RestoreAsync(Lucia(), _file.Id.Value, _v1.Id.Value, null, default);

        var firstNode = _log.FindIndex(e => e.StartsWith("node:"));
        var blobLock = _log.FindIndex(e => e.StartsWith("blob:lock"));
        var firstCounter = _log.FindIndex(e => e.StartsWith("counter:"));
        var versionAdd = _log.IndexOf($"version:add:{H('a')}");
        Assert.Equal($"node:Update:{_file.Id.Value:D}", _log[firstNode]);
        Assert.True(firstNode < blobLock && blobLock < firstCounter && firstCounter < versionAdd, string.Join(" ", _log));
        Assert.Equal($"counter:Space:{_space.Id.Value:D}:100", _log[firstCounter]);
    }

    // Escenario: restaurar la que ya es actual
    [Fact]
    public async Task Restoring_the_current_Version_is_version_already_current_and_changes_nothing()
    {
        var failure = await Fails(() => Sut().RestoreAsync(Lucia(), _file.Id.Value, _v2.Id.Value, null, default));

        Assert.Equal("version_already_current", failure.Code);
        NothingChanged();
    }

    [Fact]
    public async Task Restoring_a_Version_whose_blob_is_the_current_one_is_version_already_current()
    {
        var same = Version(_file.Id, 'b', 50, T08.AddHours(-1), current: false);
        _versions.All.Add(same);

        var failure = await Fails(() => Sut().RestoreAsync(Lucia(), _file.Id.Value, same.Id.Value, null, default));

        Assert.Equal("version_already_current", failure.Code);
    }

    // Escenario: restaurar sin cuota
    [Fact]
    public async Task Restoring_without_space_quota_is_quota_exceeded_with_its_scope_and_nothing_changes()
    {
        _space.SetQuota(200, Now);

        var failure = await Fails(() => Sut().RestoreAsync(Lucia(), _file.Id.Value, _v1.Id.Value, null, default));

        Assert.Equal("quota_exceeded", failure.Code);
        Assert.Equal("space", failure.Extensions!["scope"]);
        Assert.Equal(2, _versions.All.Count);
        Assert.Equal((150L, 150L), (SpaceUsed, UserUsed(_lucia)));
        Assert.Equal(1, _blobs.Rows[H('a')].RefCount);
        Assert.Empty(_events.Published.OfType<FileVersionCreated>());
        var rejected = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.QuotaExceeded, AuditOutcome.Denied), (rejected.Action, rejected.Outcome));
        var warning = Assert.Single(_events.Published.OfType<QuotaThresholdReached>());
        Assert.Equal(("space", 100), (warning.ScopeType, warning.Percent));
    }

    [Fact]
    public async Task Restoring_over_the_user_quota_names_the_user_scope()
    {
        _userQuotas.Quotas[new UserId(_lucia)] = new UserQuota(new UserId(_lucia), 200);

        var failure = await Fails(() => Sut().RestoreAsync(Lucia(), _file.Id.Value, _v1.Id.Value, null, default));

        Assert.Equal(("quota_exceeded", "user"), (failure.Code, failure.Extensions!["scope"]));
    }

    [Fact]
    public async Task Restoring_with_versioning_off_replaces_the_current_one_with_the_net_delta_and_publishes_the_purge()
    {
        _versions.Overrides[_root.Id] = VersioningPolicy.Create(false, null, null);

        var restored = await Sut().RestoreAsync(Lucia(), _file.Id.Value, _v1.Id.Value, null, default);

        Assert.DoesNotContain(_versions.All, v => v.Id == _v2.Id);
        Assert.Equal(2, _versions.All.Count);
        Assert.Equal((200L, 200L), (SpaceUsed, UserUsed(_lucia))); // 150 + (100 - 50)
        Assert.Equal(0, _blobs.Rows[H('b')].RefCount);
        var purged = Assert.Single(_events.Published.OfType<FileVersionPurged>());
        Assert.Equal((_v2.Id.Value, FilePurgeReason.Replaced, true), (purged.VersionId, purged.Reason, purged.WasCurrent));
        Assert.Equal([_root.Id.Value], purged.AncestorIds);
        Assert.Contains(_versions.All, v => v.Id.Value == restored.VersionId && v.IsCurrent);
    }

    [Fact]
    public async Task A_current_Version_with_a_future_SourceMTime_does_not_stop_the_restored_one_from_being_current()
    {
        _versions.All[_versions.All.IndexOf(_v2)] = _v2 with { SourceMTime = Now.AddDays(1) };

        var restored = await Sut().RestoreAsync(Lucia(), _file.Id.Value, _v1.Id.Value, null, default);

        Assert.Equal(restored.VersionId, Assert.Single(_versions.All, v => v.IsCurrent).Id.Value);
    }

    // Escenario: Versión de otro Nodo o inexistente
    [Fact]
    public async Task A_Version_of_another_Node_and_an_unknown_one_are_both_version_not_found()
    {
        var foreign = Version(_other.Id, 'c', 10, T09, current: true);
        _versions.All.Add(foreign);
        Blob('c', 10);

        var ofAnother = await Fails(() => Sut().RestoreAsync(Lucia(), _file.Id.Value, foreign.Id.Value, null, default));
        var unknown = await Fails(() => Sut().RestoreAsync(Lucia(), _file.Id.Value, Guid.NewGuid(), null, default));

        Assert.Equal(("version_not_found", "version_not_found"), (ofAnother.Code, unknown.Code));
        Assert.Equal(1, _blobs.Rows[H('c')].RefCount);
    }

    [Fact]
    public async Task Restoring_in_a_file_in_the_trash_is_node_in_trash()
    {
        Trash(_file);

        var failure = await Fails(() => Sut().RestoreAsync(Lucia(), _file.Id.Value, _v1.Id.Value, null, default));

        Assert.Equal("node_in_trash", failure.Code);
        NothingChanged();
    }

    [Fact]
    public async Task A_file_that_goes_to_the_trash_between_the_read_and_the_lock_is_node_in_trash()
    {
        _nodes.AfterLock = locked => locked.Select(n => n.Id == _file.Id ? TrashedCopy(n) : n).ToList();

        var failure = await Fails(() => Sut().RestoreAsync(Lucia(), _file.Id.Value, _v1.Id.Value, null, default));

        Assert.Equal("node_in_trash", failure.Code);
        NothingChanged();
    }

    private Node TrashedCopy(Node n) =>
        Node.Rehydrate(n.Id, n.SpaceId, n.ParentId, n.Kind, n.Name, n.DeviceId, NodeState.Trashed, Now, PrincipalRef.ForUser(new UserId(_lucia)), n.Id, null, n.CreatedAt, n.UpdatedAt);

    [Fact]
    public async Task Restoring_an_unknown_node_or_a_folder_fails_before_anything_is_locked()
    {
        var unknown = await Fails(() => Sut().RestoreAsync(Lucia(), Guid.NewGuid(), _v1.Id.Value, null, default));
        var folder = await Fails(() => Sut().RestoreAsync(Lucia(), _root.Id.Value, _v1.Id.Value, null, default));

        Assert.Equal(("node_not_found", "not_a_file"), (unknown.Code, folder.Code));
        Assert.Empty(_log);
    }

    // The order is node_not_found, then the authorization, then not_a_file (as in 0057): a denied principal learns nothing about the kind of the Node.
    [Fact]
    public async Task Restoring_a_folder_without_permission_is_denied_before_not_a_file()
    {
        OnlyReadAndHistoryForTokens();

        var failure = await Fails(() => Sut().RestoreAsync(LuciaToken(), _root.Id.Value, _v1.Id.Value, null, default));

        Assert.Equal("node_action_denied", failure.Code);
        Assert.Empty(_log);
    }

    [Fact]
    public async Task Restoring_a_Version_whose_blob_is_not_present_is_blob_missing_audited_and_nothing_changes()
    {
        _blobs.Rows[H('a')] = _blobs.Rows[H('a')] with { State = BlobState.Deleting };

        var failure = await Assert.ThrowsAsync<BlobMissingException>(() => Sut().RestoreAsync(Lucia(), _file.Id.Value, _v1.Id.Value, "10.0.0.5", default));

        Assert.Equal((H('a').Value, _v1.Id.Value, "blob_missing"), (failure.Hash, failure.VersionId, failure.Code));
        Assert.Equal(2, _versions.All.Count);
        Assert.Equal((150L, 150L), (SpaceUsed, UserUsed(_lucia)));
        var record = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.GcBlobMissing, AuditOutcome.Failed, _file.Id.Value), (record.Action, record.Outcome, record.NodeId));
        Assert.Equal((H('a').Value, _v1.Id.Value.ToString(), "10.0.0.5"), (record.Details["hash"], record.Details["versionId"], record.SourceAddress));
        Assert.Empty(_events.Published);
    }

    // Escenario: restaurar sin cuota (Espacio al 100 %)
    [Fact]
    public async Task Restoring_in_a_Space_at_100_percent_is_quota_exceeded_and_the_100_warning_is_not_published_again()
    {
        _space.SetQuota(150, Now);
        _counters.Warned[UsageScope.ForSpace(_space.Id)] = 100;

        var failure = await Fails(() => Sut().RestoreAsync(Lucia(), _file.Id.Value, _v1.Id.Value, null, default));

        Assert.Equal(("quota_exceeded", "space"), (failure.Code, failure.Extensions!["scope"]));
        Assert.Equal(2, _versions.All.Count);
        Assert.Equal((150L, 150L), (SpaceUsed, UserUsed(_lucia)));
        Assert.Empty(_events.Published.OfType<QuotaThresholdReached>());
        Assert.Equal(StorageAuditActions.QuotaExceeded, Assert.Single(_audit.Records).Action);
    }

    [Fact]
    public async Task A_far_future_current_Version_makes_the_restored_one_exactly_one_microsecond_later()
    {
        var future = Now.AddDays(30);
        _versions.All[_versions.All.IndexOf(_v2)] = _v2 with { SourceMTime = future };

        var restored = await Sut().RestoreAsync(Lucia(), _file.Id.Value, _v1.Id.Value, null, default);

        Assert.Equal(future.AddMicroseconds(1), Assert.Single(_versions.All, v => v.Id.Value == restored.VersionId).SourceMTime);
    }

    // Escenario: permiso denegado
    [Fact]
    public async Task A_Token_with_only_read_and_history_cannot_restore_and_the_denial_is_audited()
    {
        OnlyReadAndHistoryForTokens();

        var failure = await Fails(() => Sut().RestoreAsync(LuciaToken(), _file.Id.Value, _v1.Id.Value, "10.0.0.5", default));

        Assert.Equal("node_action_denied", failure.Code);
        var record = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.AccessDenied, AuditOutcome.Denied, _file.Id.Value), (record.Action, record.Outcome, record.NodeId));
        Assert.Equal("restore", record.Details["action"]);
        Assert.Empty(_log);
        Assert.Equal(2, _versions.All.Count);
    }

    [Fact]
    public async Task Restoring_needs_only_restore_with_no_implied_permission()
    {
        var asked = new List<string>();
        _decide = (_, action) => { asked.Add(action); return new AuthorizationDecision.Allowed(false); };

        await Sut().RestoreAsync(Lucia(), _file.Id.Value, _v1.Id.Value, null, default);

        Assert.Equal([NodeActions.Restore], asked);
    }

    // ---- DeleteVersion ------------------------------------------------------------------------------------------------------

    // Escenario: borrar una Versión anterior
    [Fact]
    public async Task Deleting_V1_removes_it_releases_its_blob_and_its_usage_audits_and_publishes_the_purge()
    {
        await Sut().DeleteAsync(Lucia(), _file.Id.Value, _v1.Id.Value, true, "10.0.0.5", default);

        Assert.Equal([_v2], _versions.All);
        Assert.Equal(0, _blobs.Rows[H('a')].RefCount);
        Assert.Equal(1, _blobs.Rows[H('b')].RefCount);
        Assert.Equal((50L, 50L), (SpaceUsed, UserUsed(_lucia)));
        var record = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.VersionDeleted, AuditOutcome.Succeeded, _file.Id.Value, _v1.Id.Value), (record.Action, record.Outcome, record.NodeId, record.TargetId));
        Assert.Equal((H('a').Value, "100"), (record.Details["blobHash"], record.Details["size"]));
        var purged = Assert.Single(_events.Published.OfType<FileVersionPurged>());
        Assert.Equal((_v1.Id.Value, _file.Id.Value, _space.Id.Value, H('a').Value, FilePurgeReason.Manual, false, "doc.txt"),
            (purged.VersionId, purged.NodeId, purged.SpaceId, purged.BlobHash, purged.Reason, purged.WasCurrent, purged.Name));
        Assert.Equal([_root.Id.Value], purged.AncestorIds);
    }

    [Fact]
    public async Task Deleting_releases_the_usage_of_the_author_of_the_Version_not_of_who_deletes()
    {
        var pablosOld = Version(_file.Id, 'c', 30, T08.AddHours(-1), current: false, author: _pablo);
        _versions.All.Add(pablosOld);
        Blob('c', 30);
        _counters.Used[UsageScope.ForSpace(_space.Id)] = 180;
        _counters.Used[UsageScope.ForUser(new UserId(_pablo))] = 30;

        await Sut().DeleteAsync(Lucia(), _file.Id.Value, pablosOld.Id.Value, true, null, default);

        Assert.Equal((150L, 150L, 0L), (SpaceUsed, UserUsed(_lucia), UserUsed(_pablo)));
    }

    [Fact]
    public async Task Deleting_locks_the_file_then_the_blob_then_the_counters_Space_first_before_deleting_the_Version()
    {
        await Sut().DeleteAsync(Lucia(), _file.Id.Value, _v1.Id.Value, true, null, default);

        var firstNode = _log.FindIndex(e => e.StartsWith("node:"));
        var blobLock = _log.FindIndex(e => e.StartsWith("blob:lock"));
        var firstCounter = _log.FindIndex(e => e.StartsWith("counter:"));
        var versionDelete = _log.IndexOf("version:delete");
        Assert.Equal($"node:Update:{_file.Id.Value:D}", _log[firstNode]);
        Assert.True(firstNode < blobLock && blobLock < firstCounter && firstCounter < versionDelete, string.Join(" ", _log));
        Assert.Equal($"counter:Space:{_space.Id.Value:D}:-100", _log[firstCounter]);
    }

    [Fact]
    public async Task Deleting_below_the_full_quota_lowers_the_warned_threshold()
    {
        _space.SetQuota(150, Now);
        _counters.Warned[UsageScope.ForSpace(_space.Id)] = 100;

        await Sut().DeleteAsync(Lucia(), _file.Id.Value, _v1.Id.Value, true, null, default);

        Assert.Null(_counters.Warned[UsageScope.ForSpace(_space.Id)]);
    }

    // Escenario: sin confirmación
    [Fact]
    public async Task Deleting_without_confirmation_is_confirmation_required_and_nothing_changes()
    {
        var failure = await Fails(() => Sut().DeleteAsync(Lucia(), _file.Id.Value, _v1.Id.Value, false, null, default));

        Assert.Equal("confirmation_required", failure.Code);
        NothingChanged();
    }

    // Escenario: borrar la Versión actual
    [Fact]
    public async Task Deleting_the_current_Version_is_cannot_delete_current_version_even_with_confirmation()
    {
        var failure = await Fails(() => Sut().DeleteAsync(Lucia(), _file.Id.Value, _v2.Id.Value, true, null, default));

        Assert.Equal("cannot_delete_current_version", failure.Code);
        NothingChanged();
    }

    [Fact]
    public async Task A_Version_that_becomes_current_between_the_read_and_the_lock_cannot_be_deleted()
    {
        // A concurrent commit promoted V1 (and demoted V2) while this request waited for the lock of the file.
        _nodes.AfterLock = locked =>
        {
            _versions.All[_versions.All.IndexOf(_v1)] = _v1 with { IsCurrent = true, SupersededAt = null, SourceMTime = Now };
            _versions.All[_versions.All.IndexOf(_v2)] = _v2 with { IsCurrent = false, SupersededAt = Now };
            return locked;
        };

        var failure = await Fails(() => Sut().DeleteAsync(Lucia(), _file.Id.Value, _v1.Id.Value, true, null, default));

        Assert.Equal("cannot_delete_current_version", failure.Code);
        Assert.Equal((150L, 150L), (SpaceUsed, UserUsed(_lucia)));
    }

    [Fact]
    public async Task A_Version_of_another_Node_and_an_unknown_one_are_version_not_found_when_deleting_and_nothing_changes()
    {
        var foreign = Version(_other.Id, 'c', 10, T09, current: false);
        _versions.All.Add(foreign);
        Blob('c', 10);

        var ofAnother = await Fails(() => Sut().DeleteAsync(Lucia(), _file.Id.Value, foreign.Id.Value, true, null, default));
        var unknown = await Fails(() => Sut().DeleteAsync(Lucia(), _file.Id.Value, Guid.NewGuid(), true, null, default));

        Assert.Equal(("version_not_found", "version_not_found"), (ofAnother.Code, unknown.Code));
        Assert.Contains(foreign, _versions.All);
        Assert.Equal(1, _blobs.Rows[H('c')].RefCount);
    }

    [Fact]
    public async Task Deleting_twice_the_same_Version_the_second_time_is_version_not_found()
    {
        var sut = Sut();
        await sut.DeleteAsync(Lucia(), _file.Id.Value, _v1.Id.Value, true, null, default);

        var failure = await Fails(() => sut.DeleteAsync(Lucia(), _file.Id.Value, _v1.Id.Value, true, null, default));

        Assert.Equal("version_not_found", failure.Code);
        Assert.Equal(50, SpaceUsed);
    }

    [Fact]
    public async Task Deleting_a_Version_of_a_file_in_the_trash_is_node_in_trash()
    {
        Trash(_file);

        var failure = await Fails(() => Sut().DeleteAsync(Lucia(), _file.Id.Value, _v1.Id.Value, true, null, default));

        Assert.Equal("node_in_trash", failure.Code);
        NothingChanged();
    }

    // Escenario: permiso denegado
    [Fact]
    public async Task A_Token_with_only_read_and_history_cannot_delete_and_the_denial_is_audited()
    {
        OnlyReadAndHistoryForTokens();

        var failure = await Fails(() => Sut().DeleteAsync(LuciaToken(), _file.Id.Value, _v1.Id.Value, true, "10.0.0.5", default));

        Assert.Equal("node_action_denied", failure.Code);
        var record = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.AccessDenied, "delete"), (record.Action, record.Details["action"]));
        Assert.Empty(_log);
        Assert.Contains(_v1, _versions.All);
    }

    [Fact]
    public async Task Deleting_needs_delete_and_history_and_having_only_delete_is_denied_on_history()
    {
        var asked = new List<string>();
        _decide = (_, action) =>
        {
            asked.Add(action);
            return action == NodeActions.History ? new AuthorizationDecision.Denied(DenialReason.NotPermitted) : new AuthorizationDecision.Allowed(false);
        };

        var failure = await Fails(() => Sut().DeleteAsync(Lucia(), _file.Id.Value, _v1.Id.Value, true, null, default));

        Assert.Equal("node_action_denied", failure.Code);
        Assert.Equal([NodeActions.Delete, NodeActions.History], asked);
        Assert.Contains(_v1, _versions.All);
        Assert.Equal("history", _audit.Records.Single(r => r.Action == StorageAuditActions.AccessDenied).Details["action"]);
    }

    [Fact]
    public async Task Deleting_from_an_unknown_node_or_a_folder_fails_before_anything_is_locked()
    {
        var unknown = await Fails(() => Sut().DeleteAsync(Lucia(), Guid.NewGuid(), _v1.Id.Value, true, null, default));
        var folder = await Fails(() => Sut().DeleteAsync(Lucia(), _root.Id.Value, _v1.Id.Value, true, null, default));

        Assert.Equal(("node_not_found", "not_a_file"), (unknown.Code, folder.Code));
        Assert.Empty(_log);
    }

    [Fact]
    public async Task Deleting_from_a_folder_without_permission_is_denied_before_not_a_file()
    {
        OnlyReadAndHistoryForTokens();

        var failure = await Fails(() => Sut().DeleteAsync(LuciaToken(), _root.Id.Value, _v1.Id.Value, true, null, default));

        Assert.Equal("node_action_denied", failure.Code);
        Assert.Empty(_log);
    }

    [Fact]
    public async Task A_cancellation_after_the_commit_of_a_version_restore_still_succeeds_audits_and_publishes()
    {
        var uow = new CancellingUnitOfWork(_uow);

        await Sut(uow).RestoreAsync(Lucia(), _file.Id.Value, _v1.Id.Value, null, uow.Token);

        Assert.Single(_audit.Records);
        Assert.Contains(_events.Published, e => e is FileVersionCreated);
    }

    [Fact]
    public async Task A_cancellation_after_the_commit_of_a_version_delete_still_succeeds_audits_and_publishes()
    {
        var uow = new CancellingUnitOfWork(_uow);

        await Sut(uow).DeleteAsync(Lucia(), _file.Id.Value, _v1.Id.Value, true, null, uow.Token);

        Assert.DoesNotContain(_versions.All, v => v.Id == _v1.Id);
        Assert.Single(_audit.Records);
        Assert.Contains(_events.Published, e => e is FileVersionPurged);
    }

    [Fact]
    public async Task A_cancellation_before_the_commit_of_a_version_delete_leaves_nothing()
    {
        var uow = new CancellingUnitOfWork(_uow, beforeCommit: true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Sut(uow).DeleteAsync(Lucia(), _file.Id.Value, _v1.Id.Value, true, null, uow.Token));

        Assert.Contains(_versions.All, v => v.Id == _v1.Id);
        Assert.Empty(_audit.Records);
        Assert.Empty(_events.Published);
    }
}
