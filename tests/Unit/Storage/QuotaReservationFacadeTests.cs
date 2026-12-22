using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0101 (storage.md 2.7, 3.3 and 6.5), application layer (ADR-0017): reserving quota and consuming the reservation when a Version is committed.</summary>
public class QuotaReservationFacadeTests
{
    private const long MB = 1_000_000;
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Expiry = Now.AddHours(2);

    private readonly List<string> _log = [];
    private readonly FakeSpaceRepository _spaces = new();
    private readonly FakeNodeRepository _nodes = new();
    private readonly FakeVersions _versions = new();
    private readonly FakeBlobIndex _blobs = new();
    private readonly FakeBlobStore _store = new();
    private readonly FakeUsageCounters _counters = new();
    private readonly FakeUserQuotas _userQuotas = new();
    private readonly FakeQuotaReservations _reservations = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly FakeAuditLog _audit = new();
    private readonly CapturingStorageEvents _events = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly Space _space;
    private readonly Node _docs;
    private readonly Guid _lucia = Guid.NewGuid();

    public QuotaReservationFacadeTests()
    {
        _uow.Counters = _counters;
        _nodes.Log = _log;
        _versions.Log = _log;
        _blobs.Log = _log;
        _store.Log = _log;
        _counters.Log = _log;
        var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Lucía"), SpaceKind.Shared, new UserId(_lucia), null, null, 30, Now);
        _space = space;
        _spaces.Spaces[space.Id] = space;
        _spaces.Roots[space.Id] = root;
        _nodes.Nodes[root.Id] = root;
        _docs = Node.CreateChild(NodeId.New(), NodeKind.Folder, NodeName.Create("Docs"), root, [], 20, null, Now);
        _nodes.Nodes[_docs.Id] = _docs;
        _versions.SelfAndAncestors = node => [node];
    }

    private UsageScope SpaceScope => UsageScope.ForSpace(_space.Id);
    private static UsageScope UserScope(Guid user) => UsageScope.ForUser(new UserId(user));

    private Func<string, Guid, AuthorizationDecision> _decide = (_, _) => new AuthorizationDecision.Allowed(false);

    private StorageIngestion Sut(IStorageUnitOfWork? uow = null)
    {
        var guard = new NodeAccessGuard(new DecidingAuthorization((a, n) => _decide(a, n)), _audit, _time);
        var settings = new FixedStorageSettings();
        var useCases = new NodeUseCases(_nodes, _spaces, _versions, _versions, uow ?? _uow, settings, guard, FakeReadQueries.AllowAll, new FakeCursorProtector(), _audit, _events, _time);
        var trash = new NodeTrash(_nodes, _spaces, uow ?? _uow, settings, guard, new DecidingAuthorization((_, _) => new AuthorizationDecision.Allowed(false)), FakeReadQueries.AllowAll, new FakeCursorProtector(), _audit, _events, _time);
        return new StorageIngestion(_nodes, useCases, trash, guard, _spaces, _versions, _versions, _blobs, _store, _counters, _userQuotas, _reservations, uow ?? _uow, settings, _audit, _events, new FakeIngestionReads(_nodes, _versions), _time);
    }

    private static QuotaReservationRequest Reserve(Guid holder, Guid space, Guid user, long bytes, DateTimeOffset? expires = null) =>
        new("BackupRun", holder, space, user, bytes, expires ?? Expiry);

    private QuotaReservationRequest ReserveFor(Guid holder, long bytes) => Reserve(holder, _space.Id.Value, _lucia, bytes);

    private CurrentPrincipal Principal(Guid? user = null) =>
        new(PrincipalType.Device, Guid.NewGuid(), user ?? _lucia, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);

    private static BlobHash H(char c) => new(new string(c, 64));

    private async Task<CommitVersionResult> CommitAsync(StorageIngestion sut, string name, char hash, long size, Guid? reservation = null, long share = 0, Guid? user = null,
        DateTimeOffset? mtime = null)
    {
        _blobs.Rows[H(hash)] = new BlobRecord(H(hash), size, Now, Now, 0, BlobState.Present, null, null);
        return await sut.CommitVersionAsync(Principal(user),
            new CommitVersionRequest(_docs.Id.Value, name, H(hash).Value, size, mtime ?? Now, null, reservation, share), default);
    }

    private static Guid Reserved(QuotaReservationResult result) => Assert.IsType<QuotaReservationResult.Reserved>(result).ReservationId;

    // ---- reserve ---------------------------------------------------------------------------------------------------------------

    // Escenario: reservar cuota cabe
    [Fact]
    public async Task Reserving_what_fits_adds_it_to_the_reserved_bytes_of_the_space_and_the_user()
    {
        _space.SetQuota(100 * MB, Now);
        _userQuotas.Quotas[new UserId(_lucia)] = new UserQuota(new UserId(_lucia), 100 * MB);
        _counters.Used[SpaceScope] = 10 * MB;

        var id = Reserved(await Sut().ReserveQuotaAsync(ReserveFor(Guid.NewGuid(), 60 * MB), default));

        Assert.Equal(60 * MB, _counters.Reserved[SpaceScope]);
        Assert.Equal(60 * MB, _counters.Reserved[UserScope(_lucia)]);
        var saved = Assert.Single(_reservations.Items.Values);
        Assert.Equal((id, 60 * MB, 60 * MB, ReservationState.Active, Expiry), (saved.Id.Value, saved.ReservedBytes, saved.RemainingBytes, saved.State, saved.ExpiresAt));
        Assert.Equal(10 * MB, _counters.Used[SpaceScope]);
    }

    [Fact]
    public async Task Reserving_in_a_space_and_for_a_user_without_quota_always_fits()
    {
        var id = Reserved(await Sut().ReserveQuotaAsync(ReserveFor(Guid.NewGuid(), 5_000 * MB), default));

        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal(5_000 * MB, _counters.Reserved[SpaceScope]);
    }

    // Escenario: reservar es idempotente por titular
    [Fact]
    public async Task Reserving_twice_for_the_same_holder_returns_the_same_reservation_and_counts_it_once()
    {
        var holder = Guid.NewGuid();
        var sut = Sut();

        var first = Reserved(await sut.ReserveQuotaAsync(ReserveFor(holder, 30 * MB), default));
        var second = Reserved(await sut.ReserveQuotaAsync(ReserveFor(holder, 30 * MB), default));

        Assert.Equal(first, second);
        Assert.Single(_reservations.Items);
        Assert.Equal(30 * MB, _counters.Reserved[SpaceScope]);
    }

    // Escenario: reservar sin cuota suficiente
    [Fact]
    public async Task Reserving_more_than_what_is_available_reports_the_shortfall_of_each_scope_and_changes_nothing()
    {
        _space.SetQuota(100 * MB, Now);
        _userQuotas.Quotas[new UserId(_lucia)] = new UserQuota(new UserId(_lucia), 40 * MB);
        _counters.Used[SpaceScope] = 30 * MB;
        _counters.Reserved[SpaceScope] = 20 * MB;

        var result = await Sut().ReserveQuotaAsync(ReserveFor(Guid.NewGuid(), 60 * MB), default);

        var insufficient = Assert.IsType<QuotaReservationResult.Insufficient>(result);
        Assert.Equal(
            [("space", 60 * MB, 50 * MB, 10 * MB), ("user", 60 * MB, 40 * MB, 20 * MB)],
            insufficient.Shortfalls.Select(s => (s.Scope, s.RequiredBytes, s.AvailableBytes, s.MissingBytes)).ToArray());
        Assert.Empty(_reservations.Items);
        Assert.Equal(20 * MB, _counters.Reserved[SpaceScope]);
        Assert.False(_counters.Reserved.ContainsKey(UserScope(_lucia)));
    }

    [Fact]
    public async Task The_available_bytes_of_a_shortfall_are_never_negative()
    {
        _space.SetQuota(10 * MB, Now);
        _counters.Used[SpaceScope] = 30 * MB;

        var result = await Sut().ReserveQuotaAsync(ReserveFor(Guid.NewGuid(), 1 * MB), default);

        var shortfall = Assert.Single(Assert.IsType<QuotaReservationResult.Insufficient>(result).Shortfalls);
        Assert.Equal((0, 1 * MB), (shortfall.AvailableBytes, shortfall.MissingBytes));
    }

    // Escenario: titular ya liberado
    [Fact]
    public async Task A_holder_whose_reservation_was_released_gets_Released_and_no_new_reservation()
    {
        var holder = Guid.NewGuid();
        var sut = Sut();
        Reserved(await sut.ReserveQuotaAsync(ReserveFor(holder, 30 * MB), default));
        await sut.ReleaseQuotaReservationAsync("BackupRun", holder, "Completed", default);

        var again = await sut.ReserveQuotaAsync(ReserveFor(holder, 30 * MB), default);

        Assert.IsType<QuotaReservationResult.Released>(again);
        Assert.Single(_reservations.Items);
        Assert.Equal(0, _counters.Reserved[SpaceScope]);
    }

    // Escenario: Espacio en borrado
    [Fact]
    public async Task Reserving_in_a_deleting_or_missing_space_is_SpaceDeleting()
    {
        var missing = await Sut().ReserveQuotaAsync(Reserve(Guid.NewGuid(), Guid.NewGuid(), _lucia, 1 * MB), default);
        _space.BeginDeletion(Now);
        var deleting = await Sut().ReserveQuotaAsync(ReserveFor(Guid.NewGuid(), 1 * MB), default);

        Assert.IsType<QuotaReservationResult.SpaceDeleting>(missing);
        Assert.IsType<QuotaReservationResult.SpaceDeleting>(deleting);
        Assert.Empty(_reservations.Items);
    }

    // Escenario: tiempo agotado de bloqueos
    [Fact]
    public async Task Reserving_when_the_retries_are_exhausted_is_Busy()
    {
        var result = await Sut(new BusyUnitOfWork()).ReserveQuotaAsync(ReserveFor(Guid.NewGuid(), 1 * MB), default);

        Assert.IsType<QuotaReservationResult.Busy>(result);
    }

    // ---- release, extend, list ---------------------------------------------------------------------------------------------------

    // Escenario: liberar devuelve lo que quedaba, una vez
    [Fact]
    public async Task Releasing_returns_what_remained_takes_it_off_both_counters_and_a_second_release_returns_zero()
    {
        var holder = Guid.NewGuid();
        var sut = Sut();
        var id = Reserved(await sut.ReserveQuotaAsync(ReserveFor(holder, 50 * MB), default));

        var first = await sut.ReleaseQuotaReservationAsync("BackupRun", holder, "Completed", default);
        var second = await sut.ReleaseQuotaReservationAsync("BackupRun", holder, "Completed", default);

        Assert.Equal((50 * MB, 0L), (first, second));
        Assert.Equal(0, _counters.Reserved[SpaceScope]);
        Assert.Equal(0, _counters.Reserved[UserScope(_lucia)]);
        var saved = _reservations.Items[new QuotaReservationId(id)];
        Assert.Equal((ReservationState.Released, ReservationReleaseReason.Completed, Now), (saved.State, saved.ReleaseReason, saved.ReleasedAt));
    }

    [Fact]
    public async Task Releasing_an_unknown_holder_returns_zero()
    {
        Assert.Equal(0, await Sut().ReleaseQuotaReservationAsync("BackupRun", Guid.NewGuid(), "Completed", default));
    }

    [Fact]
    public async Task Releasing_with_an_unknown_reason_or_kind_is_an_argument_error()
    {
        var sut = Sut();

        await Assert.ThrowsAsync<ArgumentException>(() => sut.ReleaseQuotaReservationAsync("BackupRun", Guid.NewGuid(), "Whatever", default));
        await Assert.ThrowsAsync<ArgumentException>(() => sut.ReleaseQuotaReservationAsync("Other", Guid.NewGuid(), "Completed", default));
    }

    // Escenario: liberar tras haber consumido solo devuelve el resto
    [Fact]
    public async Task Releasing_after_consuming_gives_back_only_the_rest()
    {
        var holder = Guid.NewGuid();
        var sut = Sut();
        var id = Reserved(await sut.ReserveQuotaAsync(ReserveFor(holder, 50 * MB), default));
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(sut, "a.bin", 'a', 20 * MB, id, 20 * MB));

        var released = await sut.ReleaseQuotaReservationAsync("BackupRun", holder, "Completed", default);

        Assert.Equal(30 * MB, released);
        Assert.Equal((20 * MB, 0L), (_counters.Used[SpaceScope], _counters.Reserved[SpaceScope]));
    }

    // Escenario: permiso denegado al consumir fuera del alcance
    [Fact]
    public async Task Consuming_outside_the_DeviceRoot_is_Denied_audited_and_leaves_the_reservation_unchanged()
    {
        var holder = Guid.NewGuid();
        var sut = Sut();
        var id = Reserved(await sut.ReserveQuotaAsync(ReserveFor(holder, 10 * MB), default));
        _decide = (_, _) => new AuthorizationDecision.Denied(DenialReason.NotPermitted);

        var result = await CommitAsync(sut, "a.bin", 'a', 4 * MB, id, 4 * MB);

        Assert.IsType<CommitVersionResult.Denied>(result);
        Assert.Equal(10 * MB, _reservations.Items[new QuotaReservationId(id)].RemainingBytes);
        Assert.Equal((0L, 10 * MB), (_counters.Used.GetValueOrDefault(SpaceScope), _counters.Reserved[SpaceScope]));
        Assert.Equal(10 * MB, _counters.Reserved[UserScope(_lucia)]);
        Assert.Equal(StorageAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
    }

    // Escenario: ampliar el plazo
    [Fact]
    public async Task Extending_moves_the_expiry_forward_only_and_does_nothing_on_a_released_reservation()
    {
        var holder = Guid.NewGuid();
        var sut = Sut();
        var id = Reserved(await sut.ReserveQuotaAsync(ReserveFor(holder, 10 * MB), default));

        Assert.Equal(QuotaReservationExtendResult.Extended, await sut.ExtendQuotaReservationAsync(id, Expiry.AddHours(1), default));
        var extended = _reservations.Items[new QuotaReservationId(id)].ExpiresAt;
        await sut.ExtendQuotaReservationAsync(id, Expiry, default);
        var notBack = _reservations.Items[new QuotaReservationId(id)].ExpiresAt;
        await sut.ReleaseQuotaReservationAsync("BackupRun", holder, "Completed", default);
        var afterRelease = await sut.ExtendQuotaReservationAsync(id, Expiry.AddDays(1), default);

        Assert.Equal(QuotaReservationExtendResult.Released, afterRelease);
        Assert.Equal((Expiry.AddHours(1), Expiry.AddHours(1)), (extended, notBack));
        Assert.Equal(Expiry.AddHours(1), _reservations.Items[new QuotaReservationId(id)].ExpiresAt);
    }

    [Fact]
    public async Task Extending_an_unknown_reservation_does_nothing()
    {
        var result = await Sut().ExtendQuotaReservationAsync(Guid.NewGuid(), Expiry, default);

        Assert.Equal(QuotaReservationExtendResult.NotFound, result);
        Assert.Empty(_reservations.Items);
    }

    // Escenario: listar reservas activas
    [Fact]
    public async Task Listing_returns_the_active_reservations_of_a_kind_created_before_the_limit()
    {
        var sut = Sut();
        var old = Guid.NewGuid();
        var released = Guid.NewGuid();
        Reserved(await sut.ReserveQuotaAsync(ReserveFor(old, 1 * MB), default));
        Reserved(await sut.ReserveQuotaAsync(ReserveFor(released, 2 * MB), default));
        await sut.ReleaseQuotaReservationAsync("BackupRun", released, "Completed", default);
        _time.Advance(TimeSpan.FromHours(1));
        Reserved(await sut.ReserveQuotaAsync(ReserveFor(Guid.NewGuid(), 3 * MB), default));

        var listed = new List<QuotaReservationInfo>();
        await foreach (var info in sut.ListActiveQuotaReservationsAsync("BackupRun", Now.AddMinutes(30), default))
            listed.Add(info);

        var one = Assert.Single(listed);
        Assert.Equal((old, 1 * MB, _space.Id.Value, _lucia, Now, Expiry), (one.HolderId, one.RemainingBytes, one.SpaceId, one.UserId, one.CreatedAt, one.ExpiresAt));
        Assert.Equal("BackupRun", one.HolderKind);
    }

    // ---- consumption on commit ---------------------------------------------------------------------------------------------------

    // Escenario: la Versión consume la reserva
    [Fact]
    public async Task A_commit_consumes_its_share_of_the_reservation_and_charges_the_usage_once()
    {
        _space.SetQuota(100 * MB, Now);
        var sut = Sut();
        var id = Reserved(await sut.ReserveQuotaAsync(ReserveFor(Guid.NewGuid(), 60 * MB), default));

        var result = await CommitAsync(sut, "a.bin", 'a', 10 * MB, id, 10 * MB);

        Assert.IsType<CommitVersionResult.Created>(result);
        Assert.Equal(10 * MB, _counters.Used[SpaceScope]);
        Assert.Equal(50 * MB, _counters.Reserved[SpaceScope]);
        Assert.Equal(10 * MB, _counters.Used[UserScope(_lucia)]);
        Assert.Equal(50 * MB, _counters.Reserved[UserScope(_lucia)]);
        Assert.Equal(50 * MB, _reservations.Items[new QuotaReservationId(id)].RemainingBytes);
        Assert.Equal(60 * MB, _reservations.Items[new QuotaReservationId(id)].ReservedBytes);
    }

    // Escenario: la parte reservada se limita a lo que queda
    [Fact]
    public async Task A_share_above_what_remains_is_capped_and_the_excess_is_checked_against_the_quota()
    {
        _space.SetQuota(100 * MB, Now);
        var sut = Sut();
        var id = Reserved(await sut.ReserveQuotaAsync(ReserveFor(Guid.NewGuid(), 10 * MB), default));

        var result = await CommitAsync(sut, "a.bin", 'a', 30 * MB, id, 30 * MB);

        Assert.IsType<CommitVersionResult.Created>(result);
        Assert.Equal((30 * MB, 0L), (_counters.Used[SpaceScope], _counters.Reserved[SpaceScope]));
        Assert.Equal(0, _reservations.Items[new QuotaReservationId(id)].RemainingBytes);
    }

    // Escenario: el exceso no cabe
    [Fact]
    public async Task The_excess_over_the_reservation_must_fit_and_a_refusal_leaves_the_reservation_untouched()
    {
        _space.SetQuota(100 * MB, Now);
        _counters.Used[SpaceScope] = 60 * MB;
        var sut = Sut();
        var id = Reserved(await sut.ReserveQuotaAsync(ReserveFor(Guid.NewGuid(), 30 * MB), default));

        // 45 MB: 30 MB reservados y 15 MB de exceso; 60 + 30 + 15 = 105 > 100.
        var result = await CommitAsync(sut, "a.bin", 'a', 45 * MB, id, 45 * MB);

        Assert.Equal("space", Assert.IsType<CommitVersionResult.QuotaExceeded>(result).Scope);
        Assert.Equal((60 * MB, 30 * MB), (_counters.Used[SpaceScope], _counters.Reserved[SpaceScope]));
        Assert.Equal(30 * MB, _reservations.Items[new QuotaReservationId(id)].RemainingBytes);
        Assert.Empty(_versions.All);
    }

    // Escenario (Q80): bajar la cuota no rechaza lo que cabe en la reserva
    [Fact]
    public async Task Lowering_the_quota_below_used_plus_reserved_does_not_refuse_a_commit_covered_by_the_reservation()
    {
        _space.SetQuota(100 * MB, Now);
        var sut = Sut();
        var id = Reserved(await sut.ReserveQuotaAsync(ReserveFor(Guid.NewGuid(), 60 * MB), default));
        _counters.Used[SpaceScope] = 30 * MB;
        _space.SetQuota(50 * MB, Now);

        var covered = await CommitAsync(sut, "a.bin", 'a', 10 * MB, id, 10 * MB);
        var notCovered = await CommitAsync(sut, "b.bin", 'b', 1 * MB);

        Assert.IsType<CommitVersionResult.Created>(covered);
        Assert.Equal((40 * MB, 50 * MB), (_counters.Used[SpaceScope], _counters.Reserved[SpaceScope]));
        Assert.Equal("space", Assert.IsType<CommitVersionResult.QuotaExceeded>(notCovered).Scope);
    }

    // Escenario: reserva ajena
    [Fact]
    public async Task A_reservation_of_another_space_or_user_is_ignored_without_locking_it_and_the_admission_is_normal()
    {
        _space.SetQuota(100 * MB, Now);
        var sut = Sut();
        var otherSpace = Reserved(await sut.ReserveQuotaAsync(Reserve(Guid.NewGuid(), _space.Id.Value, Guid.NewGuid(), 40 * MB), default));
        var locks = 0;
        _reservations.OnLock = _ => locks++;

        // La reserva es de otro usuario del mismo Espacio: no se toca; los 40 MB reservados cuentan en la admisión.
        var result = await CommitAsync(sut, "a.bin", 'a', 70 * MB, otherSpace, 70 * MB);

        Assert.Equal("space", Assert.IsType<CommitVersionResult.QuotaExceeded>(result).Scope);
        Assert.Equal(0, locks);
        Assert.Equal(40 * MB, _reservations.Items[new QuotaReservationId(otherSpace)].RemainingBytes);
        Assert.Equal(40 * MB, _counters.Reserved[SpaceScope]);
    }

    [Fact]
    public async Task An_unknown_reservation_id_is_ignored_and_the_admission_is_normal()
    {
        var result = await CommitAsync(Sut(), "a.bin", 'a', 5 * MB, Guid.NewGuid(), 5 * MB);

        Assert.IsType<CommitVersionResult.Created>(result);
        Assert.Equal(5 * MB, _counters.Used[SpaceScope]);
    }

    // Escenario: reserva liberada
    [Fact]
    public async Task A_released_reservation_is_not_consumed_and_the_commit_is_admitted_normally()
    {
        _space.SetQuota(100 * MB, Now);
        var holder = Guid.NewGuid();
        var sut = Sut();
        var id = Reserved(await sut.ReserveQuotaAsync(ReserveFor(holder, 60 * MB), default));
        await sut.ReleaseQuotaReservationAsync("BackupRun", holder, "Expired", default);

        var result = await CommitAsync(sut, "a.bin", 'a', 90 * MB, id, 90 * MB);

        Assert.IsType<CommitVersionResult.Created>(result);
        Assert.Equal((90 * MB, 0L), (_counters.Used[SpaceScope], _counters.Reserved[SpaceScope]));
        Assert.Equal(0, _reservations.Items[new QuotaReservationId(id)].RemainingBytes);
    }

    // Una Versión Unchanged o Superseded no consume.
    [Fact]
    public async Task An_unchanged_version_consumes_nothing()
    {
        var sut = Sut();
        var id = Reserved(await sut.ReserveQuotaAsync(ReserveFor(Guid.NewGuid(), 60 * MB), default));
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(sut, "a.bin", 'a', 10 * MB, id, 10 * MB));

        var again = await CommitAsync(sut, "a.bin", 'a', 10 * MB, id, 10 * MB);

        Assert.IsType<CommitVersionResult.Unchanged>(again);
        Assert.Equal(50 * MB, _reservations.Items[new QuotaReservationId(id)].RemainingBytes);
        Assert.Equal((10 * MB, 50 * MB), (_counters.Used[SpaceScope], _counters.Reserved[SpaceScope]));
    }

    // Orden global (6.4): contadores antes que la reserva.
    [Fact]
    public async Task The_counters_of_the_space_and_the_user_are_locked_before_the_reservation()
    {
        var sut = Sut();
        var id = Reserved(await sut.ReserveQuotaAsync(ReserveFor(Guid.NewGuid(), 60 * MB), default));
        _reservations.OnLock = _ => _log.Add("reservation:lock");
        _log.Clear();

        await CommitAsync(sut, "a.bin", 'a', 10 * MB, id, 10 * MB);

        var reservation = _log.IndexOf("reservation:lock");
        Assert.True(reservation > 0, "the reservation was not locked");
        Assert.True(_log.IndexOf($"lock:Space:{_space.Id.Value:D}") is >= 0 and var space && space < reservation);
        Assert.True(_log.IndexOf($"lock:User:{_lucia:D}") is >= 0 and var user && user < reservation);
        Assert.True(_log.FindLastIndex(l => l.StartsWith("version:add")) > reservation);
    }
}
