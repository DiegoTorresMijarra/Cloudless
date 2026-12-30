using System.Reflection;
using Xunit;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Clients;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0263: the AI connections of a user (identity.md 15.5).</summary>
public sealed class ConnectionsTests
{
    private static readonly Guid Folder = ApproveClientGrantTests.Folder;
    private readonly FakeClientGrants _grants = new();
    private readonly FakeAuditLog _audit = new();
    private readonly FakeIdentityProvider _provider = new();
    private readonly FakeGrantEvents _events = new();
    private readonly User _user;
    private readonly AuthenticatePasswordTests.FakeUsers _users;

    public ConnectionsTests()
    {
        _user = User.Create(UserId.New(), UserName.Create("ana"), "Ana", DeviceCloud.Identity.Domain.GlobalRole.User, null, DateTimeOffset.UtcNow);
        _user.Activate(DateTimeOffset.UtcNow);
        _users = new() { User = _user };
    }

    private ListConnections List() => new(_grants, _provider, _users, DispatchProxy.Create<IStorageQueries, Tree>(), new ApproveClientGrantTests.Reads());

    private UpdateConnection Update() => new(_grants, new ApproveClientGrant(_grants, _users, new ApproveClientGrantTests.Validator(),
        new ApproveClientGrantTests.Reads(), new ApproveClientGrantTests.Settings(), _audit, TimeProvider.System), _audit, TimeProvider.System);

    private RevokeConnection Revoke() =>
        new(_grants, new RevokeClientGrant(_grants, _provider, _events, _audit, TimeProvider.System), _audit, TimeProvider.System);

    private ClientGrant Seed(UserId? owner = null, string client = "third", params Guid[] nodes) =>
        _grants.Seed(owner ?? _user.Id, new ClientId(client), DateTimeOffset.UtcNow, nodes.Length > 0 ? nodes : [Folder], ["read", "write"]);

    private SessionInfo Session(ClientGrant grant, SessionStatus status = SessionStatus.Active)
    {
        var session = new SessionInfo(SessionId.New(), SessionKind.OAuthClient, grant.UserId, null, new ClientId(grant.ClientId),
            DateTimeOffset.UtcNow, null, status, null) { GrantId = grant.Id.Value };
        _provider.Sessions.Add(session);
        return session;
    }

    private Task<UpdateConnectionResult> PutAsync(Guid grantId, int? ifMatch, Guid[]? nodes = null, string[]? actions = null, bool? outOfBand = null) =>
        Update().ExecuteAsync(_user.Id.Value, grantId,
            new ConsentScope([.. (nodes ?? [Folder]).Select(n => n.ToString())], actions ?? ["read"], outOfBand, ifMatch), null, CancellationToken.None);

    [Fact]
    public async Task The_list_describes_each_live_grant_of_the_user()
    {
        _provider.AddThirdParty("third", "https://claude.example.org/cb");
        _provider.AddThirdParty("other");
        var first = Seed(nodes: [Folder, ApproveClientGrantTests.Unreadable]);
        var second = Seed(client: "other");
        Seed(owner: UserId.New(), client: "third");
        Session(first);
        Session(first);
        Session(first, SessionStatus.Revoked);

        var list = await List().ExecuteAsync(_user.Id.Value, CancellationToken.None);

        Assert.Equal([first.Id.Value, second.Id.Value], list.Select(c => c.GrantId));
        var view = list[0];
        Assert.Equal(("third", "Claude Desktop", "claude.example.org", 2, 1, true),
            (view.Client.ClientId, view.Client.DisplayName, view.Client.RedirectHost, view.ActiveSessions, view.Version, view.RequireOutOfBandApproval));
        Assert.Equal(["read", "write"], view.ScopeActions);
        Assert.Equal([new ConsentNodeView(Folder, "Docs", "/Docs"), new ConsentNodeView(ApproveClientGrantTests.Unreadable, Missing: true)], view.Nodes);
        Assert.Equal(0, list[1].ActiveSessions);
    }

    [Fact]
    public async Task The_owner_changes_the_scope_and_the_version_advances()
    {
        var grant = Seed();
        var result = await PutAsync(grant.Id.Value, ifMatch: 1, outOfBand: false);

        Assert.Equal(new UpdateConnectionResult(null, 2), result);
        Assert.Equal((2, false), (grant.Version, grant.RequireOutOfBandApproval));
        Assert.Equal(["read"], grant.Scope.ScopeActions.Select(a => a.Value));
        Assert.Equal(["dc.mcp"], grant.GrantedScopes);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(("identity.client_grant.updated", "read write", "read"),
            (record.Action, record.Details!["previousScopeActions"], record.Details["scopeActions"]));
    }

    [Theory]
    [InlineData(null, "grant_version_required")]
    [InlineData(7, "grant_version_mismatch")]
    public async Task A_change_without_the_version_in_force_writes_nothing(int? ifMatch, string code)
    {
        var grant = Seed();
        Assert.Equal(code, (await PutAsync(grant.Id.Value, ifMatch)).ErrorCode);
        Assert.Equal(1, grant.Version);
    }

    [Fact]
    public async Task An_invalid_scope_writes_nothing()
    {
        var grant = Seed();
        Assert.Equal("forbidden_scope_action", (await PutAsync(grant.Id.Value, 1, actions: ["share"])).ErrorCode);
        var denied = await PutAsync(grant.Id.Value, 1, nodes: [ApproveClientGrantTests.Readable]);
        Assert.Equal(("node_action_denied", (Guid?)ApproveClientGrantTests.Readable), (denied.ErrorCode, denied.NodeId));
        Assert.Equal(1, grant.Version);
    }

    [Theory]
    [InlineData("foreign", 1)]
    [InlineData("revoked", 0)]
    [InlineData("unknown", 0)]
    public async Task A_grant_that_is_not_a_live_one_of_the_user_is_not_found(string which, int denials)
    {
        var grant = Seed(owner: which == "foreign" ? UserId.New() : null);
        if (which == "revoked")
            await _grants.RevokeAsync(grant.Id, _user.Id, DateTimeOffset.UtcNow, CancellationToken.None);
        var id = which == "unknown" ? Guid.NewGuid() : grant.Id.Value;

        Assert.Equal("grant_not_found", (await PutAsync(id, 1)).ErrorCode);
        Assert.Equal(1, grant.Version);
        Assert.Equal(denials, _audit.Records.Count(r => r.Action == "identity.access.denied" && r.Outcome == AuditOutcome.Denied && r.TargetId == id));
    }

    [Fact]
    public async Task A_grant_revoked_while_it_is_being_changed_stays_revoked()
    {
        var grant = Seed();
        _grants.OnUpdating = () => _grants.RevokeAsync(grant.Id, _user.Id, DateTimeOffset.UtcNow, CancellationToken.None).Wait();

        Assert.Equal("grant_version_mismatch", (await PutAsync(grant.Id.Value, 1)).ErrorCode);
        Assert.True(grant.IsRevoked);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task Revoking_ends_the_grant_and_its_Sessions_once()
    {
        var grant = Seed();
        Session(grant);

        Assert.Null(await Revoke().ExecuteAsync(_user.Id.Value, grant.Id.Value, null, CancellationToken.None));
        Assert.Equal("grant_not_found", await Revoke().ExecuteAsync(_user.Id.Value, grant.Id.Value, null, CancellationToken.None));

        Assert.True(grant.IsRevoked);
        Assert.Equal(SessionStatus.Revoked, Assert.Single(_provider.Sessions).Status);
        Assert.Single(_audit.Records, r => r.Action == "identity.client_grant.revoked");
        Assert.Single(_events.Published);
    }

    [Fact]
    public async Task Nobody_revokes_the_grant_of_another_user()
    {
        var grant = Seed(owner: UserId.New());
        Assert.Equal("grant_not_found", await Revoke().ExecuteAsync(_user.Id.Value, grant.Id.Value, null, CancellationToken.None));
        Assert.False(grant.IsRevoked);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(("identity.access.denied", AuditOutcome.Denied, (Guid?)grant.Id.Value), (record.Action, record.Outcome, record.TargetId));
    }

    /// <summary>Every Node is an active folder called <c>Docs</c> at the root of its Space.</summary>
    public class Tree : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod!.Name switch
        {
            nameof(IStorageQueries.GetNodeLocationAsync) => Task.FromResult<NodeLocation?>(
                new NodeLocation(Guid.Empty, Guid.Empty, StorageNodeKind.Folder, null, StorageNodeState.Active)),
            nameof(IStorageQueries.GetAncestorIdsAsync) => Task.FromResult<IReadOnlyList<Guid>>([(Guid)args![0]!]),
            nameof(IStorageQueries.GetNodeNamesAsync) => Task.FromResult<IReadOnlyDictionary<Guid, string>>(
                ((IReadOnlyCollection<Guid>)args![0]!).ToDictionary(id => id, _ => "Docs")),
            var other => throw new NotSupportedException(other),
        };
    }
}
