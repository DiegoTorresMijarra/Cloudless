using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Contract.Tests.Support;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

public sealed class ListAccessibleRootsTests
{
    private readonly FakeNodeRepository _nodes = new();
    private readonly FakeSpaceRepository _spaces = new();
    private readonly HashSet<Guid> _readable = [];
    private readonly TreeBuilder _tree = new("Casa");
    private readonly Node _photos;
    private readonly Node _year;
    private readonly Node _docs;

    public ListAccessibleRootsTests()
    {
        _photos = TreeBuilder.Child(_tree.Root, [], "Fotos");
        _year = TreeBuilder.Child(_photos, [_tree.Root], "2024");
        _docs = TreeBuilder.Child(_tree.Root, [], "Docs");
        foreach (var node in new[] { _tree.Root, _photos, _year, _docs })
        {
            _nodes.Nodes[node.Id] = node;
            _readable.Add(node.Id.Value);
        }
        _spaces.Spaces[_tree.Space.Id] = _tree.Space;
    }

    private sealed class Policy(HashSet<Guid> readable) : IAuthorizationService
    {
        public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct) =>
            Task.FromResult<AuthorizationDecision>(readable.Contains(nodeId)
                ? new AuthorizationDecision.Allowed(false)
                : new AuthorizationDecision.Denied(DenialReason.NotPermitted));
    }

    private Task<IReadOnlyList<AccessibleRootView>> Run(CurrentPrincipal principal) =>
        new ListAccessibleRoots(_nodes, _spaces, new NodeAccessGuard(new Policy(_readable), new FakeAuditLog(), new FakeTimeProvider(TreeBuilder.Now)))
            .ExecuteAsync(principal, null, default);

    private static CurrentPrincipal Principal(PrincipalType type, SessionKind? session, params Node[] scope) =>
        new(type, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.User,
            session == SessionKind.Pwa ? null : new TokenScope(scope.Select(n => n.Id.Value).ToList(), [NodeActions.Read]), Guid.NewGuid(), session);

    [Theory]
    [InlineData(PrincipalType.Token, null)]
    [InlineData(PrincipalType.User, SessionKind.OAuthClient)]
    public async Task The_roots_of_the_scope_hide_what_hangs_above_them(PrincipalType type, SessionKind? session)
    {
        var roots = await Run(Principal(type, session, _photos, _docs));

        Assert.Equal([("Docs", "Casa", "/…/Docs", "folder"), ("Fotos", "Casa", "/…/Fotos", "folder")],
            roots.Select(r => (r.Name, r.SpaceName, r.Path, r.Kind)).OrderBy(r => r.Name));
    }

    [Fact]
    public async Task A_folder_below_another_accessible_one_is_not_repeated()
    {
        var roots = await Run(Principal(PrincipalType.Token, null, _year, _photos, _photos));

        Assert.Equal([_photos.Id.Value], roots.Select(r => r.Id));
    }

    [Fact]
    public async Task Deleted_unreadable_and_unknown_roots_are_left_out()
    {
        _docs.Trash(PrincipalRef.ForUser(new UserId(Guid.NewGuid())), _docs.Id, TreeBuilder.Now);
        _readable.Remove(_photos.Id.Value);
        var unknown = TreeBuilder.Child(_tree.Root, [], "Nada");

        var roots = await Run(Principal(PrincipalType.Token, null, _docs, _photos, _year, unknown));

        Assert.Equal([_year.Id.Value], roots.Select(r => r.Id));
    }

    [Fact]
    public async Task An_empty_scope_is_an_empty_list() => Assert.Empty(await Run(Principal(PrincipalType.Token, null)));

    [Theory]
    [InlineData(PrincipalType.User, SessionKind.Pwa)]
    [InlineData(PrincipalType.Device, SessionKind.Device)]
    public async Task A_session_without_a_scope_is_refused(PrincipalType type, SessionKind session)
    {
        var refused = await Assert.ThrowsAsync<NodeException>(() => Run(Principal(type, session)));

        Assert.Equal("session_kind_not_allowed", refused.Code);
    }
}
