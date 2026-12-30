using ICurrentPrincipalAccessor = DeviceCloud.Identity.Contracts.ICurrentPrincipalAccessor;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Api.Security;
using DeviceCloud.Audit.Domain;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Domain;
using Xunit;
using Actions = DeviceCloud.Authorization.Domain.NodeActions;
using StorageUserId = DeviceCloud.Storage.Domain.UserId;
using StorageDeviceId = DeviceCloud.Storage.Domain.DeviceId;

namespace DeviceCloud.Integration.Tests.Authorization;

/// <summary>
/// Issue 0049: the provisional policy of E2 with real E1 principals, real PostgreSQL and the real Host. The endpoint
/// <c>/test/authorize/{action}/{nodeId}</c> exists only here (there is no public endpoint yet): it is what a Storage use case does with
/// <see cref="NodeAccessGuard"/> (ADR-0017, integration layer).
/// </summary>
public sealed class NodeAuthorizationHttpTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private sealed class AuthorizeEndpoint : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseEndpoints(e => e.MapGet("/test/authorize/{action}/{nodeId:guid}",
                async (string action, Guid nodeId, ICurrentPrincipalAccessor accessor, NodeAccessGuard guard, CancellationToken ct) =>
                {
                    var result = await guard.RequireAsync(accessor.Current!, action, nodeId, "127.0.0.1", ct);
                    return result.IsAllowed ? Results.Ok(new { ok = true }) : Results.Json(new { code = result.ErrorCode }, statusCode: 403);
                }).RequireCurrentPrincipal());
        };
    }

    private async Task<OidcTestHost> StartAsync()
    {
        var database = $"authz_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" },
            configureServices: s => s.AddTransient<IStartupFilter, AuthorizeEndpoint>());
    }

    /// <summary>A Space of <paramref name="owner"/> with a folder and a DeviceRoot of <paramref name="device"/> below its root.</summary>
    private sealed record Tree(Guid Root, Guid Folder, Guid File, Guid DeviceRoot, Guid Space);

    private static async Task<Tree> SeedTreeAsync(OidcTestHost host, Guid owner, Guid device)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var now = DateTimeOffset.UtcNow;
        var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Space-" + owner.ToString("N")[..8]), SpaceKind.Shared, new StorageUserId(owner), null, null, 30, now);
        await sp.GetRequiredService<ISpaceRepository>().AddAsync(space, root, CancellationToken.None);
        var nodes = sp.GetRequiredService<INodeRepository>();
        var unit = sp.GetRequiredService<IStorageUnitOfWork>();

        async Task<Node> AddAsync(Node parent, string name, NodeKind kind, StorageDeviceId? deviceId = null) =>
            await unit.ExecuteAsync(async ct =>
            {
                var locked = await nodes.LockParentForInsertAsync(parent.Id, ct) ?? throw new InvalidOperationException("no parent");
                var ancestors = (await nodes.GetAncestorsAsync(locked.Id, ct)).Skip(1).Select(a => a.Node).ToList();
                var child = Node.CreateChild(NodeId.New(), kind, NodeName.Create(name), locked, ancestors, 128, deviceId, now);
                await nodes.AddAsync(child, ct);
                return child;
            }, CancellationToken.None);

        var folder = await AddAsync(root, "Docs", NodeKind.Folder);
        var file = await AddAsync(folder, "a.txt", NodeKind.File);
        var phone = await AddAsync(root, "Móvil", NodeKind.DeviceRoot, new StorageDeviceId(device));
        return new Tree(root.Id.Value, folder.Id.Value, file.Id.Value, phone.Id.Value, space.Id.Value);
    }

    private static async Task<string> SeedTokenAsync(OidcTestHost host, Guid owner, Guid[] nodeIds, string[] actions)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var generated = scope.ServiceProvider.GetRequiredService<ISecretGenerator>().NewToken(TokenKind.ApiKey);
        var now = DateTimeOffset.UtcNow;
        await scope.ServiceProvider.GetRequiredService<ITokenStore>().AddAsync(
            Token.Issue(TokenId.New(), new DeviceCloud.Identity.Domain.UserId(owner), TokenKind.ApiKey, "fixture", generated.Prefix, generated.Hash,
                TokenScope.Create(nodeIds, actions), now, now.AddDays(30), TimeSpan.FromDays(365)), CancellationToken.None);
        return generated.Secret;
    }

    private static async Task<HttpResponseMessage> CallAsync(OidcTestHost host, string bearer, string action, Guid node)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/test/authorize/{action}/{node}");
        request.Headers.Authorization = new("Bearer", bearer);
        return await host.SecureClient().SendAsync(request);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString();

    private static async Task<List<AuditEntry>> AuditAsync(OidcTestHost host, string action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().Where(e => e.Action == action).ToListAsync();
    }

    // Escenario: el propietario actúa sobre su Espacio
    [Fact]
    public async Task The_owner_acts_on_a_Node_of_their_Space_and_nothing_is_audited()
    {
        await using var host = await StartAsync();
        var owner = Guid.NewGuid();
        var bearer = await host.MintAsync("pwa", owner);
        var tree = await SeedTreeAsync(host, owner, Guid.NewGuid());

        var response = await CallAsync(host, bearer, "write", tree.File);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(await AuditAsync(host, "storage.access.denied"));
        Assert.Empty(await AuditAsync(host, "storage.superadmin.access"));
    }

    // Escenario: otro usuario no puede actuar sobre un Nodo ajeno
    [Fact]
    public async Task Another_user_is_denied_with_403_node_action_denied_and_the_denial_is_audited()
    {
        await using var host = await StartAsync();
        var owner = Guid.NewGuid();
        var tree = await SeedTreeAsync(host, owner, Guid.NewGuid());
        var stranger = Guid.NewGuid();
        var bearer = await host.MintAsync("pwa", stranger);

        var response = await CallAsync(host, bearer, "read", tree.File);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("node_action_denied", await CodeAsync(response));
        var entry = Assert.Single(await AuditAsync(host, "storage.access.denied"));
        Assert.Equal(tree.File, entry.NodeId);
        Assert.Equal(stranger, entry.PrincipalId);
        Assert.Contains("read", entry.DetailsJson);
    }

    // Escenario: un Dispositivo no comparte, administra ni emite tokens (Q49)
    [Theory]
    [InlineData("share")]
    [InlineData("admin")]
    [InlineData("token.issue")]
    public async Task A_Device_never_exercises_share_admin_or_token_issue_even_inside_its_DeviceRoot(string action)
    {
        await using var host = await StartAsync();
        var owner = Guid.NewGuid();
        var device = Guid.NewGuid();
        var tree = await SeedTreeAsync(host, owner, device);
        var bearer = await host.MintAsync("device", owner, device);

        var response = await CallAsync(host, bearer, action, tree.DeviceRoot);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("node_action_denied", await CodeAsync(response));
        Assert.Single(await AuditAsync(host, "storage.access.denied"));
    }

    [Fact]
    public async Task A_Device_acts_inside_its_DeviceRoot_but_not_outside_it()
    {
        await using var host = await StartAsync();
        var owner = Guid.NewGuid();
        var device = Guid.NewGuid();
        var tree = await SeedTreeAsync(host, owner, device);
        var bearer = await host.MintAsync("device", owner, device);

        Assert.Equal(HttpStatusCode.OK, (await CallAsync(host, bearer, "write", tree.DeviceRoot)).StatusCode);
        var outside = await CallAsync(host, bearer, "write", tree.Folder);
        Assert.Equal(HttpStatusCode.Forbidden, outside.StatusCode);
        Assert.Equal("node_action_denied", await CodeAsync(outside));
    }

    // Escenario: un cliente OAuth no comparte ni administra (Q26)
    [Theory]
    [InlineData("share")]
    [InlineData("admin")]
    [InlineData("token.issue")]
    public async Task An_OAuth_client_never_exercises_share_admin_or_token_issue_on_the_Space_of_its_user(string action)
    {
        await using var host = await StartAsync();
        var owner = Guid.NewGuid();
        var tree = await SeedTreeAsync(host, owner, Guid.NewGuid());
        await host.MintAsync("pwa", owner);
        await host.SeedGrantAsync(owner, OidcTestHost.MinterClient, tree.Root);
        var bearer = await host.MintAsync("oauth_client", owner);

        var denied = await CallAsync(host, bearer, action, tree.Folder);
        var allowed = await CallAsync(host, bearer, "read", tree.Folder);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("node_action_denied", await CodeAsync(denied));
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Single(await AuditAsync(host, "storage.access.denied"));
    }

    // Escenario: el superadmin accede a un Espacio ajeno y queda auditado
    [Fact]
    public async Task A_superadmin_reaches_the_Space_of_another_user_and_it_is_audited_but_not_their_own()
    {
        await using var host = await StartAsync();
        var owner = Guid.NewGuid();
        var tree = await SeedTreeAsync(host, owner, Guid.NewGuid());
        var superadmin = Guid.NewGuid();
        var bearer = await host.MintAsync("pwa", superadmin, role: "superadmin");
        var own = await SeedTreeAsync(host, superadmin, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.OK, (await CallAsync(host, bearer, "read", tree.File)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(host, bearer, "read", own.File)).StatusCode);

        var entry = Assert.Single(await AuditAsync(host, "storage.superadmin.access"));
        Assert.Equal(tree.File, entry.NodeId);
        Assert.Equal(superadmin, entry.PrincipalId);
    }

    private static async Task InUowAsync(OidcTestHost host, Func<IServiceProvider, CancellationToken, Task> work)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IAuthorizationUnitOfWork>().ExecuteAsync(async ct => { await work(scope.ServiceProvider, ct); return 0; }, CancellationToken.None);
    }

    private static Task AssignAsync(OidcTestHost host, Guid admin, AdminTargetType type, Guid target) =>
        InUowAsync(host, (sp, ct) => sp.GetRequiredService<IAdminAssignmentRepository>().AddAsync(
            AdminAssignment.Create(admin, AccessRole.Admin, type, target, type == AdminTargetType.User ? AccessRole.User : null,
                AdminAssignmentOrigin.Manual, DateTimeOffset.UtcNow, Guid.NewGuid()), ct));

    private static Task GrantAsync(OidcTestHost host, Tree tree, Guid node, Ace ace) =>
        InUowAsync(host, async (sp, ct) =>
        {
            var repo = sp.GetRequiredService<INodeAclRepository>();
            var acl = await repo.LockForUpdateAsync(node, tree.Space, ct);
            acl.PutAce(ace, 100);
            acl.Stamp(Guid.NewGuid(), DateTimeOffset.UtcNow);
            await repo.SaveAsync(acl, ct);
        });

    // Escenario: un admin sin asignación no alcanza el Espacio de un usuario (Q53, sustituye a la regla 6)
    [Fact]
    public async Task An_admin_without_assignment_is_denied_and_with_an_assignment_over_the_owner_is_audited_as_admin_access()
    {
        await using var host = await StartAsync();
        var plainUser = Guid.NewGuid();
        await host.MintAsync("pwa", plainUser, role: "user");
        var otherAdmin = Guid.NewGuid();
        await host.MintAsync("pwa", otherAdmin, role: "admin");
        var userTree = await SeedTreeAsync(host, plainUser, Guid.NewGuid());
        var adminTree = await SeedTreeAsync(host, otherAdmin, Guid.NewGuid());
        var admin = Guid.NewGuid();
        var bearer = await host.MintAsync("pwa", admin, role: "admin");

        var unassigned = await CallAsync(host, bearer, "read", userTree.File);
        Assert.Equal(HttpStatusCode.Forbidden, unassigned.StatusCode);
        Assert.Empty(await AuditAsync(host, "authorization.admin.access"));

        await AssignAsync(host, admin, AdminTargetType.User, plainUser);

        Assert.Equal(HttpStatusCode.OK, (await CallAsync(host, bearer, "read", userTree.File)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(host, bearer, "read", adminTree.File)).StatusCode);
        var entry = Assert.Single(await AuditAsync(host, "authorization.admin.access"));
        Assert.Equal(userTree.File, entry.NodeId);
        Assert.Equal(admin, entry.PrincipalId);
        Assert.Contains("owner", entry.DetailsJson);
        Assert.Empty(await AuditAsync(host, "storage.superadmin.access"));
    }

    // Escenario: la asignación al propietario deja de valer si este pasa a ser admin
    [Fact]
    public async Task An_assignment_over_the_owner_stops_covering_their_Spaces_when_the_owner_becomes_admin()
    {
        await using var host = await StartAsync();
        var owner = Guid.NewGuid();
        await host.MintAsync("pwa", owner, role: "user");
        var tree = await SeedTreeAsync(host, owner, Guid.NewGuid());
        var admin = Guid.NewGuid();
        var bearer = await host.MintAsync("pwa", admin, role: "admin");
        await AssignAsync(host, admin, AdminTargetType.User, owner);
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(host, bearer, "read", tree.File)).StatusCode);

        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
            var user = (await users.GetAsync(new DeviceCloud.Identity.Domain.UserId(owner), CancellationToken.None))!;
            user.ChangeRole(DeviceCloud.Identity.Domain.GlobalRole.Admin);
            await users.UpdateAsync(user, CancellationToken.None);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(host, bearer, "read", tree.File)).StatusCode);
    }

    // Escenario: una ACE de grupo concede lectura, un Nodo sin ACE se deniega y la revocación vale en la siguiente petición
    [Fact]
    public async Task A_group_ACE_grants_read_a_Node_without_ACE_is_denied_and_revoking_the_ACE_takes_effect_on_the_next_request()
    {
        await using var host = await StartAsync();
        var owner = Guid.NewGuid();
        var tree = await SeedTreeAsync(host, owner, Guid.NewGuid());
        var member = Guid.NewGuid();
        var bearer = await host.MintAsync("pwa", member);
        var group = Guid.NewGuid();
        await InUowAsync(host, async (sp, ct) =>
        {
            var groups = sp.GetRequiredService<IGroupRepository>();
            await groups.AddAsync(UserGroup.Create(group, "Familia", null, owner, DateTimeOffset.UtcNow), ct);
            await groups.AddMemberAsync(group, member, owner, DateTimeOffset.UtcNow, ct);
        });
        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(host, bearer, "read", tree.File)).StatusCode);

        await GrantAsync(host, tree, tree.Folder, Ace.Create(AcePrincipal.Group(group), Actions.Read, Actions.None));

        Assert.Equal(HttpStatusCode.OK, (await CallAsync(host, bearer, "read", tree.File)).StatusCode);
        var write = await CallAsync(host, bearer, "write", tree.File);
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        Assert.Equal("node_action_denied", await CodeAsync(write));

        await InUowAsync(host, async (sp, ct) =>
        {
            var repo = sp.GetRequiredService<INodeAclRepository>();
            var acl = await repo.LockForUpdateAsync(tree.Folder, tree.Space, ct);
            acl.RemoveAce(AcePrincipal.Group(group));
            await repo.SaveAsync(acl, ct);
        });
        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(host, bearer, "read", tree.File)).StatusCode);
    }

    // Escenario: el propietario es inmune a un deny
    [Fact]
    public async Task The_owner_is_immune_to_a_deny_ACE_on_their_own_Space()
    {
        await using var host = await StartAsync();
        var owner = Guid.NewGuid();
        var bearer = await host.MintAsync("pwa", owner);
        var tree = await SeedTreeAsync(host, owner, Guid.NewGuid());
        await GrantAsync(host, tree, tree.Folder, Ace.Create(AcePrincipal.User(owner), Actions.None, Actions.Read | Actions.Write));

        Assert.Equal(HttpStatusCode.OK, (await CallAsync(host, bearer, "write", tree.File)).StatusCode);
    }

    // Escenario: un Token solo actúa dentro de su alcance
    [Fact]
    public async Task A_Token_acts_inside_its_scope_and_is_denied_outside_it_and_for_actions_it_does_not_hold()
    {
        await using var host = await StartAsync();
        var owner = Guid.NewGuid();
        await host.MintAsync("pwa", owner);
        var tree = await SeedTreeAsync(host, owner, Guid.NewGuid());
        var secret = await SeedTokenAsync(host, owner, [tree.Folder], ["read"]);

        Assert.Equal(HttpStatusCode.OK, (await CallAsync(host, secret, "read", tree.File)).StatusCode);
        var otherAction = await CallAsync(host, secret, "write", tree.File);
        var outside = await CallAsync(host, secret, "read", tree.DeviceRoot);

        Assert.Equal(HttpStatusCode.Forbidden, otherAction.StatusCode);
        Assert.Equal("node_action_denied", await CodeAsync(otherAction));
        Assert.Equal(HttpStatusCode.Forbidden, outside.StatusCode);
        Assert.Equal(2, (await AuditAsync(host, "storage.access.denied")).Count);
    }

    [Fact]
    public async Task A_Node_that_does_not_exist_is_denied_with_the_same_403()
    {
        await using var host = await StartAsync();
        var bearer = await host.MintAsync("pwa", Guid.NewGuid());

        var response = await CallAsync(host, bearer, "read", Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("node_action_denied", await CodeAsync(response));
    }

    // ---- issue 0078: limits of Tokens, Devices and OAuth clients ----

    // Escenario: un Token no excede a su propietario
    [Fact]
    public async Task A_Token_does_not_exceed_its_owner_and_acts_inside_its_scope()
    {
        await using var host = await StartAsync();
        var lucia = Guid.NewGuid();
        await host.MintAsync("pwa", lucia);
        var tree = await SeedTreeAsync(host, lucia, Guid.NewGuid());
        var pablo = Guid.NewGuid();
        await host.MintAsync("pwa", pablo);
        await GrantAsync(host, tree, tree.Folder, Ace.Create(AcePrincipal.User(pablo), Actions.Read, Actions.None));
        var secret = await SeedTokenAsync(host, pablo, [tree.Folder], ["read", "write"]);

        Assert.Equal(HttpStatusCode.OK, (await CallAsync(host, secret, "read", tree.File)).StatusCode);
        var write = await CallAsync(host, secret, "write", tree.Folder);

        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        Assert.Equal("node_action_denied", await CodeAsync(write));
        var denied = Assert.Single(await AuditAsync(host, "storage.access.denied"));
        Assert.Equal(tree.Folder, denied.NodeId);
    }

    // Escenario: un cliente OAuth y un Dispositivo con acciones sensibles
    [Fact]
    public async Task A_Device_and_an_OAuth_client_session_keep_their_limits_with_a_real_ACL()
    {
        await using var host = await StartAsync();
        var owner = Guid.NewGuid();
        var device = Guid.NewGuid();
        var tree = await SeedTreeAsync(host, owner, device);
        var deviceBearer = await host.MintAsync("device", owner, device);
        await host.SeedGrantAsync(owner, OidcTestHost.MinterClient, tree.Root);
        var oauthBearer = await host.MintAsync("oauth_client", owner);

        Assert.Equal(HttpStatusCode.OK, (await CallAsync(host, deviceBearer, "write", tree.DeviceRoot)).StatusCode);
        Assert.Equal("node_action_denied", await CodeAsync(await CallAsync(host, deviceBearer, "share", tree.DeviceRoot)));
        Assert.Equal("node_action_denied", await CodeAsync(await CallAsync(host, deviceBearer, "read", tree.Folder)));
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(host, oauthBearer, "read", tree.File)).StatusCode);
        Assert.Equal("node_action_denied", await CodeAsync(await CallAsync(host, oauthBearer, "share", tree.Folder)));
    }

    // Escenario: la asignación de un admin solo vale en sesión Pwa (Q70)
    [Fact]
    public async Task The_assignment_of_an_admin_only_counts_in_a_Pwa_session()
    {
        await using var host = await StartAsync();
        var lucia = Guid.NewGuid();
        await host.MintAsync("pwa", lucia);
        var luciaTree = await SeedTreeAsync(host, lucia, Guid.NewGuid());
        var viajesOwner = Guid.NewGuid();
        await host.MintAsync("pwa", viajesOwner);
        var viajes = await SeedTreeAsync(host, viajesOwner, Guid.NewGuid());
        var marta = Guid.NewGuid();
        var pwa = await host.MintAsync("pwa", marta, role: "admin");
        var oauth = await host.MintAsync("oauth_client", marta);
        var device = await host.MintAsync("device", marta, Guid.NewGuid());
        var token = await SeedTokenAsync(host, marta, [luciaTree.Folder, viajes.Folder], ["read"]);
        await AssignAsync(host, marta, AdminTargetType.User, lucia);
        await AssignAsync(host, marta, AdminTargetType.Space, viajes.Space);

        foreach (var bearer in new[] { token, oauth, device })
            foreach (var node in new[] { luciaTree.File, viajes.File })
                Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(host, bearer, "read", node)).StatusCode);
        Assert.Empty(await AuditAsync(host, "authorization.admin.access"));
        Assert.Empty(await AuditAsync(host, "storage.superadmin.access"));

        Assert.Equal(HttpStatusCode.OK, (await CallAsync(host, pwa, "read", luciaTree.File)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(host, pwa, "read", viajes.File)).StatusCode);
        Assert.Equal(2, (await AuditAsync(host, "authorization.admin.access")).Count);
    }

    // Escenario: el superadmin es un usuario corriente en Token, cliente OAuth y Dispositivo (Q70)
    [Fact]
    public async Task A_superadmin_is_ordinary_in_a_Token_an_OAuth_client_and_a_Device_and_privileged_only_in_a_Pwa_session()
    {
        await using var host = await StartAsync();
        var lucia = Guid.NewGuid();
        await host.MintAsync("pwa", lucia);
        var tree = await SeedTreeAsync(host, lucia, Guid.NewGuid());
        var root = Guid.NewGuid();
        var pwa = await host.MintAsync("pwa", root, role: "superadmin");
        var oauth = await host.MintAsync("oauth_client", root);
        var device = await host.MintAsync("device", root, Guid.NewGuid());
        var token = await SeedTokenAsync(host, root, [tree.Folder], ["read"]);

        foreach (var bearer in new[] { token, oauth, device })
            Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(host, bearer, "read", tree.File)).StatusCode);
        Assert.Empty(await AuditAsync(host, "storage.superadmin.access"));

        Assert.Equal(HttpStatusCode.OK, (await CallAsync(host, pwa, "read", tree.File)).StatusCode);
        Assert.Single(await AuditAsync(host, "storage.superadmin.access"));

        await GrantAsync(host, tree, tree.Folder, Ace.Create(AcePrincipal.User(root), Actions.Read, Actions.None));
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(host, token, "read", tree.File)).StatusCode);
        Assert.Single(await AuditAsync(host, "storage.superadmin.access"));
    }
}
