using DeviceCloud.Audit.Application.Ports;
using DeviceCloud.Audit.Application.Queries;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Audit.Domain;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;

namespace DeviceCloud.Unit.Tests.Audit;

/// <summary>Issue 0090, application layer: the visibility an admin gets from <c>IAdministrationScope</c>, the validation of the query and the cursor.</summary>
public class QueryAuditTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);

    private sealed class FakeQueries(params AuditEntry[] rows) : IAuditQueries
    {
        public List<AuditQuery> Calls { get; } = [];

        public Task<IReadOnlyList<AuditEntry>> QueryAsync(AuditQuery query, CancellationToken ct)
        {
            Calls.Add(query);
            return Task.FromResult<IReadOnlyList<AuditEntry>>(rows.Take(query.Take).ToList());
        }
    }

    private sealed class FakeScope(AdministrationScopeSnapshot snapshot) : IAdministrationScope
    {
        public List<Guid> Asked { get; } = [];

        public Task<bool> CanAdministerSpaceAsync(CurrentPrincipal principal, Guid spaceId, CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> CanManageUserAsync(CurrentPrincipal principal, Guid userId, CancellationToken ct) => throw new NotSupportedException();

        public Task<AdministrationScopeSnapshot> GetScopeAsync(Guid adminUserId, CancellationToken ct)
        {
            Asked.Add(adminUserId);
            return Task.FromResult(snapshot);
        }
    }

    private sealed class FakeIdentity(params IdentityUserSummary[] users) : IIdentityQueries
    {
        public Task<string?> GetAiCredentialLabelAsync(AiCredentialRef credential, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<CurrentPrincipal?> GetAiCredentialPrincipalAsync(AiCredentialRef credential, CancellationToken ct) => throw new NotSupportedException();
        public int Calls { get; private set; }

        public Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> GetDeviceOwnerAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();

        public Task<IdentityDeviceSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<IdentityUserSummary>> ListUsersAsync(IdentityUserFilter filter, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<IdentityUserSummary>>(
                users.Where(u => filter.CreatedByUserId is null || u.CreatedByUserId == filter.CreatedByUserId).Skip(filter.Skip).Take(filter.Take).ToList());
        }

        public Task<IReadOnlyList<IdentityDeviceSummary>> ListActiveDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListAllDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class CapturingLog : IAuditLog
    {
        public List<AuditRecord> Records { get; } = [];

        public Task RecordAsync(AuditRecord record, CancellationToken ct)
        {
            Records.Add(record);
            return Task.CompletedTask;
        }
    }

    private sealed class Rig
    {
        private readonly CapturingLog log = new();

        public Rig(FakeQueries queries, FakeScope scope, FakeIdentity identity, AuditQuerySettings? settings = null)
        {
            Queries = queries;
            Scope = scope;
            Identity = identity;
            Use = new QueryAudit(queries, scope, identity, log, settings ?? AuditQuerySettings.Default, new FakeTimeProvider(Now));
        }

        public FakeQueries Queries { get; }
        public FakeScope Scope { get; }
        public FakeIdentity Identity { get; }
        public CapturingLog Log => log;
        public QueryAudit Use { get; }
    }

    private static Rig NewRig(AdministrationScopeSnapshot? snapshot = null, FakeQueries? queries = null, FakeIdentity? identity = null, AuditQuerySettings? settings = null) =>
        new(queries ?? new FakeQueries(), new FakeScope(snapshot ?? AdministrationScopeSnapshot.Empty), identity ?? new FakeIdentity(), settings);

    private static CurrentPrincipal Caller(GlobalRole role, Guid? id = null)
    {
        var user = id ?? Guid.NewGuid();
        return new CurrentPrincipal(PrincipalType.User, user, user, role, null, Guid.NewGuid(), SessionKind.Pwa);
    }

    private static AuditQueryRequest Request(string? from = null, string? to = null, string? action = null, string? principalType = null, string? principalId = null,
        string? nodeId = null, string? spaceId = null, string? targetId = null, string? targetCreatedBy = null, string? outcome = null, string? cursor = null, string? limit = null) =>
        new(from, to, action, principalType, principalId, nodeId, spaceId, targetId, targetCreatedBy, outcome, cursor, limit);

    private static AuditEntry Entry(DateTimeOffset at, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), at, "User", Guid.NewGuid(), "storage.node.created", null, "{}", "Succeeded", null, null, null, null, null, null, 1, at);

    // Escenario: el superadmin consulta todo
    [Fact]
    public async Task The_superadmin_gets_an_unrestricted_visibility_without_asking_the_scope()
    {
        var rig = NewRig();

        var result = await rig.Use.ExecuteAsync(Caller(GlobalRole.Superadmin), Request(action: "storage.*"), default);

        Assert.True(result.Succeeded, result.Error);
        var query = Assert.Single(rig.Queries.Calls);
        Assert.True(query.Visibility.Unrestricted);
        Assert.Empty(rig.Scope.Asked);
        Assert.Equal(("storage.", true), (query.Filter.Action, query.Filter.ActionIsPrefix));
    }

    // Escenario: el admin solo ve su alcance (Q57, Q53)
    [Fact]
    public async Task An_admin_gets_its_spaces_and_its_assigned_users_plus_itself()
    {
        var admin = Guid.NewGuid();
        var (space, dynamicSpace, pablo) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var rig = NewRig(new AdministrationScopeSnapshot([space, dynamicSpace], [pablo]));

        var result = await rig.Use.ExecuteAsync(Caller(GlobalRole.Admin, admin), Request(), default);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal([admin], rig.Scope.Asked);
        var visibility = Assert.Single(rig.Queries.Calls).Visibility;
        Assert.False(visibility.Unrestricted);
        Assert.Equal(new[] { space, dynamicSpace }.Order(), visibility.SpaceIds.Order());
        Assert.Equal(new[] { pablo, admin }.Order(), visibility.UserIds.Order());
    }

    [Fact]
    public async Task An_admin_with_an_empty_scope_sees_only_itself_and_the_user_ids_have_no_duplicates()
    {
        var admin = Guid.NewGuid();
        var rig = NewRig(new AdministrationScopeSnapshot([], [admin]));

        await rig.Use.ExecuteAsync(Caller(GlobalRole.Admin, admin), Request(), default);

        var visibility = Assert.Single(rig.Queries.Calls).Visibility;
        Assert.Empty(visibility.SpaceIds);
        Assert.Equal([admin], visibility.UserIds);
    }

    // Escenario: el admin pide un Espacio fuera de su alcance: el filtro no amplía la visibilidad
    [Fact]
    public async Task A_filter_by_a_space_out_of_scope_does_not_widen_the_visibility()
    {
        var mine = Guid.NewGuid();
        var other = Guid.NewGuid();
        var rig = NewRig(new AdministrationScopeSnapshot([mine], []));

        await rig.Use.ExecuteAsync(Caller(GlobalRole.Admin), Request(spaceId: other.ToString(), principalId: other.ToString(), targetId: other.ToString()), default);

        var query = Assert.Single(rig.Queries.Calls);
        Assert.Equal([mine], query.Visibility.SpaceIds);
        Assert.DoesNotContain(other, query.Visibility.UserIds);
        Assert.Equal(other, query.Filter.SpaceId);
    }

    // Escenario: permiso denegado a un user
    [Fact]
    public async Task A_user_is_denied_with_insufficient_role_and_nothing_is_queried()
    {
        var user = Guid.NewGuid();
        var rig = NewRig();

        var result = await rig.Use.ExecuteAsync(Caller(GlobalRole.User, user), Request(), default);

        Assert.Equal(AuditQueryErrors.InsufficientRole, result.Error);
        Assert.Empty(rig.Queries.Calls);
        Assert.Empty(rig.Scope.Asked);
        var denial = Assert.Single(rig.Log.Records);
        Assert.Equal(("authorization.access.denied", AuditOutcome.Denied, user), (denial.Action, denial.Outcome, denial.Principal.Id));
        Assert.Equal("audit.query", denial.Details["operation"]);
        Assert.Equal("insufficient_role", denial.Details["reason"]);
    }

    // Revision E3 (defensa en profundidad, authorization.md 6): ni el superadmin con un Token o una Sesion OAuthClient consulta la auditoria
    [Theory]
    [InlineData(PrincipalType.Token, null)]
    [InlineData(PrincipalType.User, SessionKind.OAuthClient)]
    [InlineData(PrincipalType.Device, SessionKind.Device)]
    public async Task A_non_interactive_superadmin_is_interactive_session_required_and_nothing_is_queried(PrincipalType type, SessionKind? kind)
    {
        var id = Guid.NewGuid();
        var rig = NewRig();

        var result = await rig.Use.ExecuteAsync(new CurrentPrincipal(type, id, id, GlobalRole.Superadmin, null, null, kind), Request(), default);

        Assert.Equal("interactive_session_required", result.Error);
        Assert.Empty(rig.Queries.Calls);
        var denial = Assert.Single(rig.Log.Records);
        Assert.Equal(("authorization.access.denied", AuditOutcome.Denied), (denial.Action, denial.Outcome));
        Assert.Equal("audit.query", denial.Details!["operation"]);
        Assert.Equal("interactive_session_required", denial.Details["reason"]);
    }

    [Fact]
    public async Task A_succeeded_query_is_not_audited()
    {
        var rig = NewRig();

        await rig.Use.ExecuteAsync(Caller(GlobalRole.Superadmin), Request(), default);

        Assert.Empty(rig.Log.Records);
    }

    // Escenario: acciones de un admin sobre los usuarios que creó (Q62)
    [Fact]
    public async Task TargetCreatedBy_is_resolved_through_Identity_and_keeps_the_visibility()
    {
        var marta = Guid.NewGuid();
        var (titere, otro) = (Guid.NewGuid(), Guid.NewGuid());
        var identity = new FakeIdentity(
            new IdentityUserSummary(titere, "titere", "Títere", GlobalRole.User, IdentityUserStatus.Active, marta),
            new IdentityUserSummary(otro, "pablo", "Pablo", GlobalRole.User, IdentityUserStatus.Active, Guid.NewGuid()));
        var rig = NewRig(new AdministrationScopeSnapshot([], [titere]), identity: identity);

        var result = await rig.Use.ExecuteAsync(Caller(GlobalRole.Admin), Request(targetCreatedBy: marta.ToString()), default);

        Assert.True(result.Succeeded, result.Error);
        var query = Assert.Single(rig.Queries.Calls);
        Assert.Equal([titere], query.TargetIds);
        Assert.False(query.Visibility.Unrestricted);
        Assert.Contains(titere, query.Visibility.UserIds);
    }

    [Fact]
    public async Task TargetCreatedBy_of_a_user_who_created_nobody_answers_empty_without_querying_the_audit()
    {
        var rig = NewRig();

        var result = await rig.Use.ExecuteAsync(Caller(GlobalRole.Superadmin), Request(targetCreatedBy: Guid.NewGuid().ToString()), default);

        Assert.True(result.Succeeded, result.Error);
        Assert.Empty(result.Page!.Items);
        Assert.Null(result.Page.NextCursor);
        Assert.Empty(rig.Queries.Calls);
    }

    // Escenario: consulta no válida
    [Fact]
    public async Task A_range_longer_than_the_maximum_is_invalid_audit_query()
    {
        var rig = NewRig();
        var to = Now;
        var from = to.AddDays(-500);

        var result = await rig.Use.ExecuteAsync(Caller(GlobalRole.Superadmin), Request(from: from.ToString("O"), to: to.ToString("O")), default);

        Assert.Equal(AuditQueryErrors.InvalidAuditQuery, result.Error);
        Assert.Empty(rig.Queries.Calls);
    }

    [Fact]
    public async Task A_range_of_exactly_the_maximum_is_accepted_and_a_missing_to_means_now()
    {
        var rig = NewRig(settings: new AuditQuerySettings(500, 366));

        var result = await rig.Use.ExecuteAsync(Caller(GlobalRole.Superadmin), Request(from: Now.AddDays(-366).ToString("O")), default);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(Now, Assert.Single(rig.Queries.Calls).Filter.To ?? Now);
    }

    [Theory]
    [InlineData("from", "yesterday")]
    [InlineData("to", "2026-13-45")]
    [InlineData("principalId", "not-a-guid")]
    [InlineData("nodeId", "not-a-guid")]
    [InlineData("spaceId", "not-a-guid")]
    [InlineData("targetId", "not-a-guid")]
    [InlineData("targetCreatedBy", "not-a-guid")]
    [InlineData("principalType", "Wizard")]
    [InlineData("outcome", "Maybe")]
    [InlineData("limit", "abc")]
    [InlineData("limit", "0")]
    [InlineData("limit", "-5")]
    [InlineData("action", "storage.*.created")]
    [InlineData("action", "*")]
    public async Task A_malformed_parameter_is_invalid_audit_query(string name, string value)
    {
        var rig = NewRig();
        var request = name switch
        {
            "from" => Request(from: value),
            "to" => Request(to: value),
            "principalId" => Request(principalId: value),
            "nodeId" => Request(nodeId: value),
            "spaceId" => Request(spaceId: value),
            "targetId" => Request(targetId: value),
            "targetCreatedBy" => Request(targetCreatedBy: value),
            "principalType" => Request(principalType: value),
            "outcome" => Request(outcome: value),
            "limit" => Request(limit: value),
            _ => Request(action: value),
        };

        var result = await rig.Use.ExecuteAsync(Caller(GlobalRole.Superadmin), request, default);

        Assert.Equal(AuditQueryErrors.InvalidAuditQuery, result.Error);
        Assert.Empty(rig.Queries.Calls);
    }

    [Fact]
    public async Task From_after_to_is_invalid_audit_query()
    {
        var rig = NewRig();

        var result = await rig.Use.ExecuteAsync(Caller(GlobalRole.Superadmin), Request(from: Now.ToString("O"), to: Now.AddDays(-1).ToString("O")), default);

        Assert.Equal(AuditQueryErrors.InvalidAuditQuery, result.Error);
    }

    [Fact]
    public async Task A_malformed_cursor_is_invalid_cursor()
    {
        var rig = NewRig();

        var result = await rig.Use.ExecuteAsync(Caller(GlobalRole.Superadmin), Request(cursor: "!!not-a-cursor"), default);

        Assert.Equal(AuditQueryErrors.InvalidCursor, result.Error);
        Assert.Empty(rig.Queries.Calls);
    }

    // Paginación: se pide limit+1 y el cursor es el (At, Id) de la última entrada devuelta
    [Fact]
    public async Task The_page_is_limited_clamped_and_continues_with_a_cursor_of_the_last_entry()
    {
        var entries = Enumerable.Range(0, 60).Select(i => Entry(Now.AddMinutes(-i))).ToArray();
        var rig = NewRig(queries: new FakeQueries(entries), settings: new AuditQuerySettings(50, 366));

        var first = await rig.Use.ExecuteAsync(Caller(GlobalRole.Superadmin), Request(limit: "10"), default);
        var clamped = await rig.Use.ExecuteAsync(Caller(GlobalRole.Superadmin), Request(limit: "9999"), default);
        var last = await rig.Use.ExecuteAsync(Caller(GlobalRole.Superadmin), Request(limit: "100"), default);

        Assert.Equal(11, rig.Queries.Calls[0].Take);
        Assert.Equal(entries.Take(10).Select(e => e.Id), first.Page!.Items.Select(i => i.Id));
        Assert.NotNull(first.Page.NextCursor);
        Assert.Equal(51, rig.Queries.Calls[1].Take);
        Assert.Equal(50, clamped.Page!.Items.Count);
        Assert.NotNull(clamped.Page.NextCursor);
        Assert.Equal(51, rig.Queries.Calls[2].Take);
        Assert.Equal(50, last.Page!.Items.Count);

        var next = await rig.Use.ExecuteAsync(Caller(GlobalRole.Superadmin), Request(limit: "10", cursor: first.Page.NextCursor), default);
        var cursor = rig.Queries.Calls[3].After;
        Assert.True(next.Succeeded, next.Error);
        Assert.Equal((entries[9].At, entries[9].Id), (cursor!.At, cursor.Id));
    }

    [Fact]
    public async Task A_short_page_has_no_cursor_and_the_view_carries_repeatCount_and_lastAt()
    {
        var at = Now.AddMinutes(-5);
        var aggregated = new AuditEntry(Guid.NewGuid(), at, "User", Guid.NewGuid(), "authorization.access.denied", null, "{}", "Denied", null, null, null, null, "key", at, 4, at.AddSeconds(30));
        var rig = NewRig(queries: new FakeQueries(aggregated));

        var result = await rig.Use.ExecuteAsync(Caller(GlobalRole.Superadmin), Request(), default);

        var view = Assert.Single(result.Page!.Items);
        Assert.Equal((4, at, at.AddSeconds(30)), (view.RepeatCount, view.At, view.LastAt));
        Assert.Null(result.Page.NextCursor);
    }
}
