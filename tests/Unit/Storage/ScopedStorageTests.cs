using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Quota;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using DomainUserId = DeviceCloud.Storage.Domain.UserId;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Q152 (storage.md 9): a scoped credential gets the totals of the user and only the own Spaces whose root it can read.</summary>
public class ScopedStorageTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    /// <summary>The batch port only: the use case cannot ask one root at a time.</summary>
    private sealed class BatchAuthorization : IAuthorizationQueries
    {
        public HashSet<Guid> Readable { get; } = [];
        public List<(string Action, IReadOnlyCollection<Guid> Nodes)> Batches { get; } = [];

        public Task<IReadOnlySet<string>> GetEffectiveActionsAsync(CurrentPrincipal principal, Guid nodeId, CancellationToken ct) => throw new NotSupportedException();

    public Task<NewReadersResult> GetNewReadersAsync(Guid nodeId, Guid destParentId, int maxCandidates, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, AuthorizationDecision>> AuthorizeManyAsync(CurrentPrincipal principal, string action, IReadOnlyCollection<Guid> nodeIds, CancellationToken ct)
        {
            Batches.Add((action, nodeIds));
            return Task.FromResult<IReadOnlyDictionary<Guid, AuthorizationDecision>>(nodeIds.Distinct().ToDictionary(id => id, id => Readable.Contains(id)
                ? (AuthorizationDecision)new AuthorizationDecision.Allowed(false)
                : new AuthorizationDecision.Denied(DenialReason.NodeNotFound)));
        }
    }

    private readonly FakeStorageQueries _queries = new();
    private readonly FakeSpaceRepository _spaces = new();
    private readonly FakeIdentityQueries _identity = new();
    private readonly FakeAuditLog _audit = new();
    private readonly BatchAuthorization _authorization = new();
    private readonly Guid _user = Guid.NewGuid();
    private readonly Space _casa;
    private readonly Space _trabajo;

    public ScopedStorageTests()
    {
        _casa = AddSpace("Casa");
        _trabajo = AddSpace("Trabajo");
        _queries.Summaries[_user] = new UserStorageSummary(_user, 700, 1_000,
            [new SpaceStorageSummary(_casa.Id.Value, "Casa", "personal", 500, null), new SpaceStorageSummary(_trabajo.Id.Value, "Trabajo", "shared", 200, null)], 50);
    }

    private Space AddSpace(string name)
    {
        var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create(name), SpaceKind.Shared, new DomainUserId(_user), null, null, 30, Now);
        _spaces.Spaces[space.Id] = space;
        return space;
    }

    private StorageQuotas Sut() => new(_queries, new FakeUserQuotas(), new FakeUsageCounters(), _spaces, new FakeUnitOfWork(), _identity,
        new StorageAdministrationGate(new FakeAdministrationScope()), _audit, new FakeTimeProvider(Now), _authorization);

    private CurrentPrincipal Session(SessionKind kind, GlobalRole role = GlobalRole.User) =>
        new(PrincipalType.User, _user, _user, role, null, Guid.NewGuid(), kind);

    private CurrentPrincipal Token() => new(PrincipalType.Token, Guid.NewGuid(), _user, GlobalRole.User, null, null, null);

    private void AssertTotals(UserStorageView view) =>
        Assert.Equal((700L, 1_000L, 50L, 70.0), (view.UsedBytes, view.QuotaBytes, view.ReservedBytes, view.Percent));

    [Theory]
    [InlineData(GlobalRole.User)]
    [InlineData(GlobalRole.Superadmin)]
    public async Task An_oauth_client_session_gets_only_the_spaces_whose_root_it_can_read_and_audits_nothing(GlobalRole role)
    {
        _authorization.Readable.Add(_casa.RootNodeId.Value);

        var view = await Sut().GetMyStorageAsync(Session(SessionKind.OAuthClient, role), default);

        Assert.Equal(["Casa"], view.Spaces.Select(s => s.Name));
        AssertTotals(view);
        var batch = Assert.Single(_authorization.Batches);
        Assert.Equal(NodeActions.Read, batch.Action);
        Assert.Equivalent(new[] { _casa.RootNodeId.Value, _trabajo.RootNodeId.Value }, batch.Nodes, strict: true);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task An_oauth_client_session_without_grant_sees_no_space()
    {
        var view = await Sut().GetMyStorageAsync(Session(SessionKind.OAuthClient), default);

        Assert.Empty(view.Spaces);
        AssertTotals(view);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task A_token_without_scope_in_the_principal_is_still_filtered()
    {
        var view = await Sut().GetMyStorageAsync(Token(), default);

        Assert.Empty(view.Spaces);
        AssertTotals(view);
    }

    [Fact]
    public async Task A_pwa_session_gets_every_space_without_asking_for_authorization()
    {
        var view = await Sut().GetMyStorageAsync(Session(SessionKind.Pwa), default);

        Assert.Equal(["Casa", "Trabajo"], view.Spaces.Select(s => s.Name));
        Assert.Empty(_authorization.Batches);
    }
}
