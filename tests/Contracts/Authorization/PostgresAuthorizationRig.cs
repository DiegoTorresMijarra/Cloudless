using System.Runtime.CompilerServices;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Contract.Tests.Identity;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;
using IdentityDomain = DeviceCloud.Identity.Domain;
using StorageDomain = DeviceCloud.Storage.Domain;

namespace DeviceCloud.Contract.Tests.Authorization;

/// <summary>
/// One PostgreSQL and one real Host (Identity, Storage and Authorization persistence, ADR-0002) for the whole class. Every test builds its
/// <see cref="AuthorizationWorld"/> with fresh ids, so the tests share the database without seeing each other.
/// </summary>
public sealed class AuthorizationPostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private WebApplicationFactory<Program>? _factory;
    private string _connectionString = "";

    public IServiceProvider Services => (_factory ?? throw new InvalidOperationException("Not started.")).Services;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        _connectionString = new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString()) { Database = "authz_contract" }.ConnectionString;
        var created = await _postgres.ExecScriptAsync("CREATE DATABASE authz_contract;");
        Assert.True(created.ExitCode == 0, created.Stderr);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:DeviceCloud", _connectionString);
            b.UseSetting("Storage:BlobStore:FileSystem:RootPath", Path.Combine(Path.GetTempPath(), "dc-contract-blobs", Guid.NewGuid().ToString("N")));
            b.UseSetting("DataProtection:CertificatePath", OpenIddictHarness.Certificate.Value);
            b.UseSetting("Identity:PublicUrls:0", OpenIddictHarness.PublicUrl);
            b.UseSetting("Identity:Argon2:MemoryKiB", "19456");
            b.UseSetting("Identity:Argon2:Iterations", "2");
        });
        _ = _factory.Server; // starts the Host: migrations of every module
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        if (_factory is not null)
            await _factory.DisposeAsync();
        using var connection = new NpgsqlConnection(_connectionString);
        NpgsqlConnection.ClearPool(connection);
        await _postgres.DisposeAsync();
    }
}

/// <summary>Writes an <see cref="AuthorizationWorld"/> into the real stores through their repositories (never through SQL).</summary>
internal static class PostgresWorldSeeder
{
    public static async Task SeedAsync(IServiceProvider services, AuthorizationWorld world)
    {
        await using var scope = services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var now = DateTimeOffset.UtcNow;
        var ct = CancellationToken.None;

        var users = sp.GetRequiredService<IUserRepository>();
        foreach (var (id, role) in world.Roles)
        {
            var domainRole = role switch
            {
                DeviceCloud.Identity.Contracts.GlobalRole.Superadmin => IdentityDomain.GlobalRole.Superadmin,
                DeviceCloud.Identity.Contracts.GlobalRole.Admin => IdentityDomain.GlobalRole.Admin,
                _ => IdentityDomain.GlobalRole.User,
            };
            var user = IdentityDomain.User.Create(new IdentityDomain.UserId(id), IdentityDomain.UserName.Create("u" + id.ToString("N")[..24]),
                world.NameOf(id), domainRole, null, now);
            if (world.InactiveUsers.Contains(id))
                user.Deactivate(user.Id, now);
            else
                user.Activate(now);
            await users.AddAsync(user, ct);
        }

        var spaces = sp.GetRequiredService<ISpaceRepository>();
        var nodes = sp.GetRequiredService<INodeRepository>();
        var unit = sp.GetRequiredService<IStorageUnitOfWork>();
        foreach (var (spaceId, (name, rootId)) in world.SpaceInfo)
        {
            var (space, root) = StorageDomain.Space.Create(new StorageDomain.SpaceId(spaceId), new StorageDomain.NodeId(rootId),
                StorageDomain.NodeName.Create(name + "-" + spaceId.ToString("N")[..8]), StorageDomain.SpaceKind.Shared, new StorageDomain.UserId(world.SpaceOwners[spaceId]), null, null, 30, now);
            await spaces.AddAsync(space, root, ct);
        }

        // Insertion order of the world is parent first.
        foreach (var node in world.Nodes.Where(n => n.ParentId is not null))
        {
            var kind = node.Kind switch
            {
                StorageNodeKind.File => StorageDomain.NodeKind.File,
                StorageNodeKind.DeviceRoot => StorageDomain.NodeKind.DeviceRoot,
                _ => StorageDomain.NodeKind.Folder,
            };
            await unit.ExecuteAsync(async token =>
            {
                var parent = await nodes.LockParentForInsertAsync(new StorageDomain.NodeId(node.ParentId!.Value), token) ?? throw new InvalidOperationException("no parent");
                var ancestors = (await nodes.GetAncestorsAsync(parent.Id, token)).Skip(1).Select(a => a.Node).ToList();
                var child = StorageDomain.Node.CreateChild(new StorageDomain.NodeId(node.Id), kind, StorageDomain.NodeName.Create(node.Name), parent, ancestors, 128,
                    node.DeviceId is { } d ? new StorageDomain.DeviceId(d) : null, now);
                await nodes.AddAsync(child, token);
                return child;
            }, ct);
        }

        var groups = sp.GetRequiredService<IGroupRepository>();
        var author = world.Roles.Keys.FirstOrDefault();
        foreach (var (groupId, members) in world.Groups)
        {
            await groups.AddAsync(UserGroup.Create(groupId, world.GroupNames.GetValueOrDefault(groupId) ?? "g-" + groupId.ToString("N"), null, author, now), ct);
            foreach (var member in members)
                await groups.AddMemberAsync(groupId, member, author, now, ct);
        }

        var acls = sp.GetRequiredService<INodeAclRepository>();
        var authorization = sp.GetRequiredService<IAuthorizationUnitOfWork>();
        foreach (var (nodeId, (cut, aces)) in world.Acls)
        {
            var located = world.Get(nodeId);
            var acl = new NodeAcl(nodeId, located.SpaceId);
            foreach (var ace in aces)
                acl.PutAce(ace, 256);
            if (cut)
                acl.SetInheritanceCut(located.Kind == StorageNodeKind.File ? AclNodeKind.File : AclNodeKind.Folder, located.ParentId is null);
            acl.Stamp(author, now);
            await authorization.ExecuteAsync(async token =>
            {
                await acls.SaveAsync(acl, token);
                return 0;
            }, ct);
        }

        var assignments = sp.GetRequiredService<IAdminAssignmentRepository>();
        foreach (var (admin, type, target) in world.Assignments)
            await assignments.AddAsync(AdminAssignment.Create(admin, AccessRole.Admin, type, target,
                type == AdminTargetType.User ? AccessRole.User : null, AdminAssignmentOrigin.Manual, now, admin), ct);
    }
}

/// <summary>
/// The real implementation of <see cref="IAuthorizationService"/> over PostgreSQL, Identity and Storage (issue 0092) passes the same suite as the
/// in-memory one: the tables A to D of authorization.md 5.2 and the E2 behaviour that E3 keeps.
/// </summary>
public sealed class PostgresAuthorizationServiceContractTests(AuthorizationPostgresFixture fixture)
    : AuthorizationServiceContractTests, IClassFixture<AuthorizationPostgresFixture>, IAsyncLifetime
{
    private readonly ConditionalWeakTable<AuthorizationWorld, Task> _seeded = new();
    private readonly List<AsyncServiceScope> _scopes = [];

    protected override async Task<IAuthorizationService> CreateAsync(AuthorizationWorld world)
    {
        await _seeded.GetValue(world, w => PostgresWorldSeeder.SeedAsync(fixture.Services, w));
        var scope = fixture.Services.CreateAsyncScope(); // its own request cache, as one request would have
        _scopes.Add(scope);
        return scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var scope in _scopes)
            await scope.DisposeAsync();
    }
}
