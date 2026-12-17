using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Quota;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0068 (storage.md 6.12, 6.14 N4 and N5), application layer (ADR-0017): delete a Space and purge it in the background, with fakes of every port.</summary>
public class SpaceDeletionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeNodeRepository _nodes = new();
    private readonly FakeSpaceRepository _spaces = new();
    private readonly FakeVersions _versions = new();
    private readonly FakeBlobIndex _blobs = new();
    private readonly FakeUsageCounters _counters = new();
    private readonly FakeQuotaReservations _reservations = new();
    private readonly FakeUserQuotas _userQuotas = new();
    private readonly FakeIdentityQueries _identity = new();
    private readonly FakeAuditLog _audit = new();
    private readonly CapturingStorageEvents _events = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly IdentityUserSummary _root;
    private readonly IdentityUserSummary _lucia;
    private readonly Space _space;
    private readonly Node _spaceRoot;
    private int _blobSeed;

    /// <summary>Plays the part of the repository in a batch: deletes the deepest Nodes below the root, their Versions, and removes nothing else.</summary>
    private sealed class FakePurger(SpaceDeletionTests t) : ISpaceContentPurger
    {
        public Action<int>? OnBatch { get; set; }
        private int _batches;

        public Task<PurgeResult> PurgeSpaceBatchAsync(SpaceId space, NodeId rootNode, int batch, CancellationToken ct)
        {
            OnBatch?.Invoke(++_batches);
            var below = t._nodes.Nodes.Values.Where(n => n.SpaceId == space && n.Id != rootNode)
                .Select(n => (Node: n, Depth: t._nodes.GetAncestorsAsync(n.Id, ct).Result.Count))
                .OrderByDescending(x => x.Depth).ThenBy(x => x.Node.Id.Value).Take(batch).Select(x => x.Node.Id).ToList();
            var gone = t._versions.All.Where(v => below.Contains(v.NodeId)).ToList();
            var purged = gone.Select(v => new PurgedVersion(v.Id, v.NodeId, v.BlobHash, v.Size, new UserId(t._lucia.Id), t._nodes.Nodes[v.NodeId].Name.Value,
                t._nodes.GetAncestorsAsync(v.NodeId, ct).Result.Where(a => a.Depth > 0).Select(a => a.Node.Id.Value).ToList(), v.IsCurrent)).ToList();
            t._versions.All.RemoveAll(v => below.Contains(v.NodeId));
            foreach (var id in below) t._nodes.Nodes.Remove(id);
            var rootGone = !t._nodes.Nodes.Values.Any(n => n.SpaceId == space && n.Id != rootNode);
            return Task.FromResult(new PurgeResult(space, below.Count, false, purged, below, rootGone));
        }
    }

    private readonly FakePurger _purger;

    public SpaceDeletionTests()
    {
        _root = _identity.Add("root", GlobalRole.Superadmin);
        _lucia = _identity.Add("lucia");
        _purger = new FakePurger(this);
        (_space, _spaceRoot) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Viajes"), SpaceKind.Shared, new UserId(_lucia.Id), new UserId(_root.Id), null, 30, Now);
        _spaces.Spaces[_space.Id] = _space;
        _spaces.Roots[_space.Id] = _spaceRoot;
        _nodes.Nodes[_spaceRoot.Id] = _spaceRoot;
    }

    private SpaceDeletion Sut(int batchSize = 500) =>
        new(_spaces, _nodes, _purger, _versions, _versions, _blobs, _counters, _userQuotas, new FakeUnitOfWork(), _identity, new StorageAdministrationGate(new FakeAdministrationScope()), _audit, _events, _reservations, new QuotaReservationReleaser(_counters, _reservations, new FakeUnitOfWork(), _time), _time) { BatchSize = batchSize };

    private static CurrentPrincipal Principal(IdentityUserSummary user, SessionKind kind = SessionKind.Pwa) =>
        new(PrincipalType.User, user.Id, user.Id, user.Role, null, Guid.NewGuid(), kind);

    private Node Add(Node parent, string name, NodeKind kind = NodeKind.Folder)
    {
        var node = Node.CreateChild(NodeId.New(), kind, NodeName.Create(name), parent, [], 20, null, Now);
        _nodes.Nodes[node.Id] = node;
        return node;
    }

    /// <summary>A File with <paramref name="versions"/> Versions of 10 bytes uploaded by lucia, with their Blobs, references and usage.</summary>
    private void AddFile(Node parent, string name, int versions = 1)
    {
        var file = Add(parent, name, NodeKind.File);
        for (var i = 0; i < versions; i++)
        {
            var hash = new BlobHash((++_blobSeed).ToString("x").PadLeft(64, '0'));
            _blobs.Rows[hash] = new BlobRecord(hash, 10, Now, Now, 1, BlobState.Present, null, null);
            var current = i == versions - 1;
            _versions.All.Add(new FileVersion(FileVersionId.New(), file.Id, hash, 10, Now.AddMinutes(i), Now.AddMinutes(i), PrincipalRef.ForUser(new UserId(_lucia.Id)), null, current,
                current ? null : Now.AddMinutes(i + 1)));
            _counters.Used[UsageScope.ForSpace(_space.Id)] = SpaceUsed + 10;
            _counters.Used[UsageScope.ForUser(new UserId(_lucia.Id))] = UserUsed + 10;
        }
    }

    private long SpaceUsed => _counters.Used.GetValueOrDefault(UsageScope.ForSpace(_space.Id));
    private long UserUsed => _counters.Used.GetValueOrDefault(UsageScope.ForUser(new UserId(_lucia.Id)));

    private void Viajes()
    {
        var europa = Add(_spaceRoot, "Europa");
        var italia = Add(europa, "Italia");
        AddFile(italia, "roma.jpg", 2);
        AddFile(europa, "mapa.pdf");
        AddFile(_spaceRoot, "notas.txt", 3);
    }

    private static async Task<SpaceException> Fails(Func<Task> action) => await Assert.ThrowsAsync<SpaceException>(action);

    // ---- DeleteSpace ----

    [Fact]
    public async Task The_superadmin_marks_the_Space_as_deleting_and_it_stops_being_listed()
    {
        Viajes();

        await Sut().DeleteAsync(Principal(_root), _space.Id.Value, "Viajes", "10.0.0.1", default);

        Assert.Equal(SpaceState.Deleting, _spaces.Spaces[_space.Id].State);
        // Nothing is purged yet: that is the job of the background pass.
        Assert.Equal(6, _nodes.Nodes.Count);
        Assert.Equal(60, SpaceUsed);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(StorageAuditActions.SpaceDeleted, record.Action);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Equal(AuditPrincipal.User(_root.Id), record.Principal);
        Assert.Equal("Viajes", record.Details!["name"]);
        Assert.Equal("60", record.Details["usedBytes"]);

        var authorization = new FakeAuthorization(_spaces);
        var useCases = new SpaceUseCases(_spaces, new FakeUnitOfWork(), _counters, _identity, new StorageAdministrationGate(new FakeAdministrationScope()), new FixedStorageSettings(), authorization,
            new NodeAccessGuard(authorization, _audit, _time), _audit, _events, _time);
        Assert.Empty(await useCases.ListAsync(Principal(_root), null, null, null, default));
        // A query by Id still works: the Space is visible as Deleting.
        Assert.Equal("deleting", (await useCases.GetAsync(Principal(_root), _space.Id.Value, null, default)).State);
    }

    [Theory]
    [InlineData("viajes 2")]
    [InlineData("viajes")]
    [InlineData("")]
    [InlineData(null)]
    public async Task A_name_that_is_not_the_exact_one_is_a_confirmation_mismatch_and_nothing_changes(string? confirmName)
    {
        var error = await Fails(() => Sut().DeleteAsync(Principal(_root), _space.Id.Value, confirmName, null, default));

        Assert.Equal("confirmation_mismatch", error.Code);
        Assert.Equal(SpaceState.Active, _spaces.Spaces[_space.Id].State);
        Assert.Empty(_audit.Records);
        Assert.Equal(0, _spaces.Updates);
    }

    [Fact]
    public async Task The_personal_Space_of_an_active_user_cannot_be_deleted()
    {
        var (personal, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("lucia"), SpaceKind.Personal, new UserId(_lucia.Id), null, null, 30, Now);
        _spaces.Spaces[personal.Id] = personal;
        _spaces.Roots[personal.Id] = root;

        var error = await Fails(() => Sut().DeleteAsync(Principal(_root), personal.Id.Value, "lucia", null, default));

        Assert.Equal("personal_space_in_use", error.Code);
        Assert.Equal(SpaceState.Active, _spaces.Spaces[personal.Id].State);
    }

    // Revision 0068: la reactivacion del propietario entre la comprobacion y el bloqueo deshace la baja
    [Fact]
    public async Task A_personal_Space_whose_owner_is_reactivated_before_the_lock_is_not_deleted()
    {
        var (personal, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("lucia"), SpaceKind.Personal, new UserId(_lucia.Id), null, null, 30, Now);
        _spaces.Spaces[personal.Id] = personal;
        _spaces.Roots[personal.Id] = root;
        _identity.SetStatus(_lucia.Id, IdentityUserStatus.Deactivated);
        var reads = 0;
        _identity.OnGetUser = id =>
        {
            if (id == _lucia.Id && ++reads == 2) // the check before the transaction saw Deactivated; inside it the user is Active again
                _identity.SetStatus(id, IdentityUserStatus.Active);
        };

        var error = await Fails(() => Sut().DeleteAsync(Principal(_root), personal.Id.Value, "lucia", null, default));

        Assert.Equal("personal_space_in_use", error.Code);
        Assert.Equal(SpaceState.Active, _spaces.Spaces[personal.Id].State);
        Assert.Equal(0, _spaces.Updates);
    }

    [Fact]
    public async Task The_personal_Space_of_a_deactivated_user_can_be_deleted()
    {
        var (personal, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("lucia"), SpaceKind.Personal, new UserId(_lucia.Id), null, null, 30, Now);
        _spaces.Spaces[personal.Id] = personal;
        _spaces.Roots[personal.Id] = root;
        _identity.SetStatus(_lucia.Id, IdentityUserStatus.Deactivated);

        await Sut().DeleteAsync(Principal(_root), personal.Id.Value, "lucia", null, default);

        Assert.Equal(SpaceState.Deleting, _spaces.Spaces[personal.Id].State);
    }

    [Fact]
    public async Task The_owner_with_role_user_cannot_delete_their_own_Space_and_the_denial_is_audited()
    {
        var error = await Fails(() => Sut().DeleteAsync(Principal(_lucia), _space.Id.Value, "Viajes", "10.0.0.2", default));

        Assert.Equal("space_not_manageable", error.Code);
        Assert.Equal(SpaceState.Active, _spaces.Spaces[_space.Id].State);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(StorageAuditActions.AccessDenied, record.Action);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
        Assert.Equal("delete", record.Details!["operation"]);
    }

    [Fact]
    public async Task A_Token_of_the_superadmin_needs_an_interactive_session()
    {
        var token = new CurrentPrincipal(PrincipalType.Token, Guid.NewGuid(), _root.Id, GlobalRole.Superadmin, null, null, null);

        var error = await Fails(() => Sut().DeleteAsync(token, _space.Id.Value, "Viajes", null, default));

        Assert.Equal("interactive_session_required", error.Code);
        Assert.Equal(SpaceState.Active, _spaces.Spaces[_space.Id].State);
    }

    [Fact]
    public async Task A_Space_that_does_not_exist_is_not_found()
    {
        var error = await Fails(() => Sut().DeleteAsync(Principal(_root), Guid.NewGuid(), "Viajes", null, default));

        Assert.Equal("space_not_found", error.Code);
    }

    [Fact]
    public async Task Deleting_a_Space_that_is_already_being_deleted_is_space_deleting()
    {
        await Sut().DeleteAsync(Principal(_root), _space.Id.Value, "Viajes", null, default);

        var error = await Fails(() => Sut().DeleteAsync(Principal(_root), _space.Id.Value, "Viajes", null, default));

        Assert.Equal("space_deleting", error.Code);
    }

    [Fact]
    public async Task A_change_of_owner_between_the_check_and_the_lock_is_space_owner_changed()
    {
        var other = _identity.Add("otto");
        // The fake locks by reading again: the owner changes after the use case read the Space and before it locks it.
        var reads = 0;
        _spaces.OnGet = id =>
        {
            if (++reads != 2) return;
            var s = _spaces.Spaces[id];
            _spaces.Spaces[id] = Space.Rehydrate(s.Id, s.Name, s.Kind, new UserId(other.Id), s.CreatedByUserId, s.RootNodeId, s.QuotaBytes, s.TrashDays,
                s.Versioning, s.State, s.OwnerInactiveSince, s.CreatedAt, Now);
        };

        var error = await Fails(() => Sut().DeleteAsync(Principal(_root), _space.Id.Value, "Viajes", null, default));

        Assert.Equal("space_owner_changed", error.Code);
        Assert.Equal(SpaceState.Active, _spaces.Spaces[_space.Id].State);
    }

    // ---- ProcessSpaceDeletion ----

    [Fact]
    public async Task The_pass_purges_every_Node_and_Version_discounts_the_quotas_and_removes_the_Space()
    {
        Viajes();
        await Sut().DeleteAsync(Principal(_root), _space.Id.Value, "Viajes", null, default);
        _audit.Records.Clear();

        var result = await Sut(batchSize: 2).ProcessAsync(default);

        Assert.Equal(1, result.SpacesCompleted);
        Assert.Equal(5, result.NodesPurged); // the root of the Space is removed by the repository, not counted as a batch Node
        Assert.Equal(6, result.VersionsPurged);
        Assert.Equal(60, result.BytesFreed);
        Assert.Equal(0, result.FailedSpaces);
        Assert.Empty(_versions.All);
        Assert.Equal(0, SpaceUsed);
        Assert.Equal(0, UserUsed);
        Assert.All(_blobs.Rows.Values, b => Assert.Equal(0, b.RefCount));
        Assert.Empty(_spaces.Spaces);

        var purged = _events.Published.OfType<FileVersionPurged>().ToList();
        Assert.Equal(6, purged.Count);
        Assert.All(purged, p => Assert.Equal(FilePurgeReason.SpaceDeleted, p.Reason));
        Assert.Equal(_space.Id.Value, Assert.Single(_events.Published.OfType<SpaceDeleted>()).SpaceId);
        // SpaceDeleted goes last, after every FileVersionPurged.
        Assert.IsType<SpaceDeleted>(_events.Published[^1]);

        var record = Assert.Single(_audit.Records);
        Assert.Equal(StorageAuditActions.SpaceDeletionCompleted, record.Action);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Equal(AuditPrincipal.System, record.Principal);
        Assert.Equal("60", record.Details!["bytesFreed"]);
    }

    [Fact]
    public async Task A_pass_without_Spaces_to_delete_does_nothing_and_audits_nothing()
    {
        Viajes();

        var result = await Sut().ProcessAsync(default);

        Assert.Equal(0, result.SpacesCompleted);
        Assert.Equal(0, result.Batches);
        Assert.Empty(_audit.Records);
        Assert.Equal(60, SpaceUsed);
    }

    [Fact]
    public async Task A_deletion_cut_short_is_resumed_by_the_next_pass_and_the_counters_add_up()
    {
        Viajes();
        await Sut().DeleteAsync(Principal(_root), _space.Id.Value, "Viajes", null, default);
        _audit.Records.Clear();
        _purger.OnBatch = n =>
        {
            if (n == 2) throw new InvalidOperationException("the process died");
        };

        var first = await Sut(batchSize: 2).ProcessAsync(default);

        Assert.Equal(0, first.SpacesCompleted);
        Assert.Equal(1, first.FailedSpaces);
        Assert.NotNull(first.Errors);
        Assert.Equal(SpaceState.Deleting, _spaces.Spaces[_space.Id].State);
        // What the committed batch did stays done, and counters match what is left.
        Assert.Equal(_versions.All.Sum(v => v.Size), SpaceUsed);
        Assert.Equal(SpaceUsed, UserUsed);
        Assert.Equal(AuditOutcome.Failed, Assert.Single(_audit.Records).Outcome);

        _purger.OnBatch = null;
        var second = await Sut(batchSize: 2).ProcessAsync(default);

        Assert.Equal(1, second.SpacesCompleted);
        Assert.Empty(_spaces.Spaces);
        Assert.Equal(0, SpaceUsed);
        Assert.Equal(0, UserUsed);
        Assert.Empty(_versions.All);
    }

    [Fact]
    public async Task A_Space_that_is_not_deleting_is_never_touched_by_the_pass()
    {
        Viajes();
        var other = _identity.Add("otto");
        var (kept, keptRoot) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Otto"), SpaceKind.Shared, new UserId(other.Id), null, null, 30, Now);
        _spaces.Spaces[kept.Id] = kept;
        _nodes.Nodes[keptRoot.Id] = keptRoot;
        await Sut().DeleteAsync(Principal(_root), _space.Id.Value, "Viajes", null, default);

        await Sut().ProcessAsync(default);

        Assert.True(_spaces.Spaces.ContainsKey(kept.Id));
        Assert.True(_nodes.Nodes.ContainsKey(keptRoot.Id));
        Assert.False(_spaces.Spaces.ContainsKey(_space.Id));
    }

    [Fact]
    public async Task A_cancelled_pass_keeps_what_was_committed_and_reports_the_interruption()
    {
        Viajes();
        await Sut().DeleteAsync(Principal(_root), _space.Id.Value, "Viajes", null, default);
        using var cts = new CancellationTokenSource();
        _purger.OnBatch = n =>
        {
            if (n == 2) cts.Cancel();
        };

        var result = await Sut(batchSize: 2).ProcessAsync(cts.Token);

        Assert.Equal("cancelled", result.Interruption);
        Assert.Equal(0, result.SpacesCompleted);
        Assert.Equal(SpaceState.Deleting, _spaces.Spaces[_space.Id].State);
        Assert.Equal(_versions.All.Sum(v => v.Size), SpaceUsed);
    }

    [Fact]
    public async Task The_pass_releases_the_reservations_of_the_Space_with_reason_SpaceDeleted_and_discounts_the_user()
    {
        Viajes();
        var userScope = UsageScope.ForUser(new UserId(_lucia.Id));
        var reservation = QuotaReservation.Create(new ReservationHolder(ReservationHolderKind.BackupRun, Guid.NewGuid()), _space.Id, new UserId(_lucia.Id), 40, Now, Now.AddHours(6));
        _reservations.Items[reservation.Id] = reservation;
        _counters.Reserved[UsageScope.ForSpace(_space.Id)] = 40;
        _counters.Reserved[userScope] = 90; // 50 belong to another Space of the user
        await Sut().DeleteAsync(Principal(_root), _space.Id.Value, "Viajes", null, default);

        await Sut(batchSize: 2).ProcessAsync(default);

        Assert.False(reservation.IsActive);
        Assert.Equal(ReservationReleaseReason.SpaceDeleted, reservation.ReleaseReason);
        Assert.Equal(50, _counters.Reserved[userScope]);
    }
}
