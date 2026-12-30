using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Quota;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using DomainUserId = DeviceCloud.Storage.Domain.UserId;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

internal sealed class FakeStorageQueries : IStorageQueries
{
        public Task<IReadOnlyList<ActiveQuotaReservationDetail>> ListActiveQuotaReservationsByScopeAsync(Guid? spaceId, Guid? userId, CancellationToken ct) => throw new NotSupportedException();
    public Task<Guid?> GetVersionNodeIdAsync(Guid versionId, CancellationToken ct) => throw new NotSupportedException();

    public Dictionary<Guid, UserStorageSummary> Summaries { get; } = [];

    public Task<UserStorageSummary> GetUserStorageSummaryAsync(Guid userId, CancellationToken ct) =>
        Task.FromResult(Summaries.GetValueOrDefault(userId) ?? new UserStorageSummary(userId, 0, null, []));

    public Task<NodeLocation?> GetNodeLocationAsync(Guid nodeId, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<Guid>> GetAncestorIdsAsync(Guid nodeId, CancellationToken ct) => throw new NotSupportedException();
    public Task<bool> IsInSubtreeAsync(Guid nodeId, IReadOnlyCollection<Guid> roots, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<Guid>> ListDeviceRootIdsAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<Guid>> ListSpaceIdsOwnedByAsync(IReadOnlyCollection<Guid> ownerUserIds, CancellationToken ct) => throw new NotSupportedException();
    public Task<StorageSpaceSummary?> GetSpaceSummaryAsync(Guid spaceId, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<Guid>> ListSubtreeNodeIdsAsync(Guid rootId, Guid? cursor, int limit, CancellationToken ct) => throw new NotSupportedException();

    public Task<IReadOnlyDictionary<Guid, string>> GetNodeNamesAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> GetAncestorIdsManyAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyDictionary<Guid, NodeLocation>> GetNodeLocationsManyAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct) => throw new NotSupportedException();

}

/// <summary>Issue 0056, application layer (ADR-0017): <c>GetMyStorage</c>, <c>GetUserStorage</c>, <c>SetUserQuota</c> and <c>RecomputeUsage</c> with fakes.</summary>
public class StorageQuotasTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeStorageQueries _queries = new();
    private readonly FakeUserQuotas _quotas = new();
    private readonly FakeUsageCounters _counters = new();
    private readonly FakeSpaceRepository _spaces = new();
    private readonly FakeIdentityQueries _identity = new();
    private readonly FakeAuditLog _audit = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly FakeAdministrationScope Scope = new();

    private StorageQuotas Sut(IStorageUnitOfWork? uow = null) => new(_queries, _quotas, _counters, _spaces, uow ?? new FakeUnitOfWork(), _identity, new StorageAdministrationGate(Scope), _audit, _time, null!);

    private static CurrentPrincipal Pwa(IdentityUserSummary user) =>
        new(PrincipalType.User, user.Id, user.Id, user.Role, null, Guid.NewGuid(), SessionKind.Pwa);

    // Escenario: la papelera cuenta (el contador no se libera al enviar a la papelera; el resumen lo lee tal cual)
    [Fact]
    public async Task My_storage_reports_usage_quota_percent_and_my_spaces()
    {
        var lucia = _identity.Add("lucia");
        var space = Guid.NewGuid();
        _queries.Summaries[lucia.Id] = new UserStorageSummary(lucia.Id, 10_000_000, 40_000_000,
            [new SpaceStorageSummary(space, "lucia", "personal", 12_000_000, null)]);

        var view = await Sut().GetMyStorageAsync(Pwa(lucia), default);

        Assert.Equal((10_000_000L, 40_000_000L, 25.0), (view.UsedBytes, view.QuotaBytes, view.Percent));
        var s = Assert.Single(view.Spaces);
        Assert.Equal(("lucia", "personal", 12_000_000L, (long?)null), (s.Name, s.Kind, s.UsedBytes, s.QuotaBytes));
    }

    [Fact]
    public async Task Without_a_quota_the_percent_is_null_and_it_is_capped_at_100_above_the_quota()
    {
        var lucia = _identity.Add("lucia");
        _queries.Summaries[lucia.Id] = new UserStorageSummary(lucia.Id, 5, null, []);
        Assert.Null((await Sut().GetMyStorageAsync(Pwa(lucia), default)).Percent);

        _queries.Summaries[lucia.Id] = new UserStorageSummary(lucia.Id, 800, 500, []);
        Assert.Equal(100.0, (await Sut().GetMyStorageAsync(Pwa(lucia), default)).Percent);
    }

    // Escenario: el superadmin fija la cuota de un usuario
    [Fact]
    public async Task The_superadmin_sets_a_user_quota_and_it_is_audited_with_the_previous_and_the_new_value()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        _quotas.Quotas[new DomainUserId(lucia.Id)] = new UserQuota(new DomainUserId(lucia.Id), 1_000);

        await Sut().SetUserQuotaAsync(Pwa(root), lucia.Id, 2_000_000_000, null, default);

        Assert.Equal(2_000_000_000, _quotas.Quotas[new DomainUserId(lucia.Id)].QuotaBytes);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(StorageAuditActions.QuotaChanged, record.Action);
        Assert.Equal(lucia.Id, record.TargetId);
        Assert.Equal(("1000", "2000000000", "user"), (record.Details["previousQuotaBytes"], record.Details["quotaBytes"], record.Details["scope"]));
    }

    [Fact]
    public async Task A_null_quota_removes_the_limit_and_a_negative_one_is_invalid()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        await Sut().SetUserQuotaAsync(Pwa(root), lucia.Id, 5, null, default);

        await Sut().SetUserQuotaAsync(Pwa(root), lucia.Id, null, null, default);
        var invalid = await Assert.ThrowsAsync<SpaceException>(() => Sut().SetUserQuotaAsync(Pwa(root), lucia.Id, -1, null, default));

        Assert.Null(_quotas.Quotas[new DomainUserId(lucia.Id)].QuotaBytes);
        Assert.Equal(StorageErrorCodes.InvalidQuota, invalid.Code);
    }

    [Fact]
    public async Task An_unknown_user_is_user_not_found()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);

        var e = await Assert.ThrowsAsync<SpaceException>(() => Sut().SetUserQuotaAsync(Pwa(root), Guid.NewGuid(), 5, null, default));
        var g = await Assert.ThrowsAsync<SpaceException>(() => Sut().GetUserStorageAsync(Pwa(root), Guid.NewGuid(), null, default));

        Assert.Equal(("user_not_found", "user_not_found"), (e.Code, g.Code));
    }

    // Escenario: un admin intenta fijar la cuota de otro admin
    [Fact]
    public async Task An_admin_cannot_set_the_quota_of_another_admin_and_the_denial_is_audited()
    {
        var ana = _identity.Add("ana", GlobalRole.Admin);
        var otto = _identity.Add("otto", GlobalRole.Admin);
        Scope.Restrict(); // ana has no assigned users

        var e = await Assert.ThrowsAsync<SpaceException>(() => Sut().SetUserQuotaAsync(Pwa(ana), otto.Id, 5, "10.0.0.1", default));
        var g = await Assert.ThrowsAsync<SpaceException>(() => Sut().GetUserStorageAsync(Pwa(ana), otto.Id, null, default));

        Assert.Equal(("user_not_manageable", "user_not_manageable"), (e.Code, g.Code));
        Assert.Empty(_quotas.Quotas);
        var denied = _audit.Records.First();
        Assert.Equal((StorageAuditActions.AccessDenied, DeviceCloud.Audit.Contracts.AuditOutcome.Denied, otto.Id), (denied.Action, denied.Outcome, denied.TargetId));
        Assert.Equal("10.0.0.1", denied.SourceAddress);
    }

    [Fact]
    public async Task An_admin_manages_the_assigned_users_only_and_a_plain_user_manages_nobody()
    {
        var ana = _identity.Add("ana", GlobalRole.Admin);
        var lucia = _identity.Add("lucia");
        Scope.Restrict(lucia.Id);
        await Sut().SetUserQuotaAsync(Pwa(ana), lucia.Id, 5, null, default);
        // E3 (issue 0081): the admin is no longer a manageable user of their own; only the assigned ones are.
        Assert.Equal("user_not_manageable", (await Assert.ThrowsAsync<SpaceException>(() => Sut().SetUserQuotaAsync(Pwa(ana), ana.Id, 5, null, default))).Code);

        var e = await Assert.ThrowsAsync<SpaceException>(() => Sut().SetUserQuotaAsync(Pwa(lucia), lucia.Id, 99, null, default));

        Assert.Equal("user_not_manageable", e.Code);
        Assert.Equal(5, _quotas.Quotas[new DomainUserId(lucia.Id)].QuotaBytes);
    }

    [Fact]
    public async Task A_non_interactive_session_is_refused()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        var token = new CurrentPrincipal(PrincipalType.Token, Guid.NewGuid(), root.Id, GlobalRole.Superadmin, null, Guid.NewGuid(), SessionKind.OAuthClient);

        var e = await Assert.ThrowsAsync<SpaceException>(() => Sut().SetUserQuotaAsync(token, lucia.Id, 5, null, default));

        Assert.Equal("interactive_session_required", e.Code);
    }

    // Escenario: deriva corregida
    [Fact]
    public async Task Recompute_corrects_a_drifted_counter_and_audits_it_only_when_there_is_drift()
    {
        var drifted = UsageScope.ForSpace(SpaceId.New());
        var exact = UsageScope.ForUser(new DomainUserId(Guid.NewGuid()));
        _counters.Used[drifted] = 999;
        _counters.Real[drifted] = 120;
        _counters.Used[exact] = 50;
        _counters.Real[exact] = 50;

        var result = await Sut().RecomputeUsageAsync(default);

        Assert.Equal((2, 1), (result.Scopes, result.Corrected));
        Assert.Equal(120, _counters.Used[drifted]);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(StorageAuditActions.UsageDriftCorrected, record.Action);
        Assert.Equal(drifted.Id, record.TargetId);
        Assert.Equal(("space", "-879"), (record.Details["scopeType"], record.Details["driftBytes"]));
        Assert.Equal(DeviceCloud.Audit.Contracts.AuditPrincipalType.System, record.Principal.Type);
    }

    // Hallazgo 8: cada ámbito en su unidad de trabajo, un fallo no aborta la pasada y el umbral avisado se reajusta.
    [Fact]
    public async Task Recompute_runs_each_scope_in_its_own_unit_of_work_and_a_failing_scope_does_not_abort_the_pass()
    {
        var first = UsageScope.ForSpace(SpaceId.New());
        var broken = UsageScope.ForUser(new DomainUserId(Guid.NewGuid()));
        var last = UsageScope.ForUser(new DomainUserId(Guid.NewGuid()));
        foreach (var scope in new[] { first, broken, last })
        {
            _counters.Used[scope] = 100;
            _counters.Real[scope] = 60;
        }
        _counters.RecomputeFaults[broken] = new InvalidOperationException("boom");
        var uow = new RecordingUnitOfWork(new FakeUnitOfWork());

        var result = await Sut(uow).RecomputeUsageAsync(default);

        Assert.Equal((3, 2, 1), (result.Scopes, result.Corrected, result.Failed));
        Assert.Equal(3, uow.Trace.Count(t => t == "begin"));
        Assert.Equal(60, _counters.Used[first]);
        Assert.Equal(60, _counters.Used[last]);
        Assert.Equal(100, _counters.Used[broken]);
        Assert.Equal(2, _audit.Records.Count(r => r.Action == StorageAuditActions.UsageDriftCorrected));
        var failed = Assert.Single(_audit.Records, r => r.Action == StorageAuditActions.UsageRecomputeFailed);
        Assert.Equal((broken.Id, DeviceCloud.Audit.Contracts.AuditOutcome.Failed), (failed.TargetId, failed.Outcome));
    }

    [Fact]
    public async Task Recompute_cancellation_is_not_swallowed()
    {
        var scope = UsageScope.ForSpace(SpaceId.New());
        _counters.Used[scope] = 5;
        _counters.RecomputeFaults[scope] = new OperationCanceledException();

        await Assert.ThrowsAsync<OperationCanceledException>(() => Sut().RecomputeUsageAsync(default));
    }

    [Fact]
    public async Task Recompute_lowers_a_stale_warned_threshold_to_the_real_level_of_the_Space_and_of_the_user()
    {
        var (space, _) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Familia"), SpaceKind.Shared, new DomainUserId(Guid.NewGuid()), null, 100, 30, Now);
        _spaces.Spaces[space.Id] = space;
        var spaceScope = UsageScope.ForSpace(space.Id);
        var user = new DomainUserId(Guid.NewGuid());
        _quotas.Quotas[user] = new UserQuota(user, 1000);
        var userScope = UsageScope.ForUser(user);
        (_counters.Used[spaceScope], _counters.Real[spaceScope], _counters.Warned[spaceScope]) = (950, 40, 100);
        (_counters.Used[userScope], _counters.Real[userScope], _counters.Warned[userScope]) = (900, 850, 100);

        await Sut().RecomputeUsageAsync(default);

        Assert.Null(_counters.Warned[spaceScope]);
        Assert.Equal(80, _counters.Warned[userScope]);
    }

    // Hallazgo 11: el valor anterior se lee con bloqueo.
    [Fact]
    public async Task SetUserQuota_reads_the_previous_value_with_the_lock()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");

        await Sut().SetUserQuotaAsync(Pwa(root), lucia.Id, 7, null, default);

        Assert.Equal(1, _quotas.ForUpdateReads);
        Assert.Equal("none", Assert.Single(_audit.Records).Details["previousQuotaBytes"]);
    }
}
