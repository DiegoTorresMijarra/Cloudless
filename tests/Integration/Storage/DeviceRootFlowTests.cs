using System.Net;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Devices;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using DomainNodeId = DeviceCloud.Storage.Domain.NodeId;
using DomainPrincipalType = DeviceCloud.Storage.Domain.PrincipalType;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0054 (storage.md 6.3, 6.13), integration layer (ADR-0017): the DeviceRoot of every Device with the real Host, the real device link
/// (0028), the real relink (0029) and PostgreSQL.
/// </summary>
public sealed class DeviceRootFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string LinkGrant = "urn:devicecloud:params:oauth:grant-type:device_link_code";

    private async Task<string> NewDatabaseAsync()
    {
        var database = $"deviceroots_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres"));
        await admin.OpenAsync();
        await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
        await create.ExecuteNonQueryAsync();
        return fixture.ConnectionStringFor(database);
    }

    private sealed class AdjustableClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private static Task<OidcTestHost> StartAsync(string connectionString, TimeProvider? clock = null) =>
        OidcTestHost.StartAsync(connectionString, harness: true, settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" }, clock: clock);

    private static async Task<T> InScopeAsync<T>(OidcTestHost host, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    /// <summary>"lucia" Active with her personal Space (the seed does not publish UserCreated); returns her id and the root Node.</summary>
    private static async Task<(Guid User, Guid Root)> LuciaWithSpaceAsync(OidcTestHost host, string name = "lucia")
    {
        var user = (await SeedUserAsync(host, name, IdentityRole.User)).Value;
        var space = await InScopeAsync(host, sp => sp.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(user, default));
        return (user, space!.RootNodeId.Value);
    }

    private static async Task<(Guid DeviceId, string AccessToken)> LinkAsync(OidcTestHost host, string userName, string deviceName)
    {
        var body = await LinkRawAsync(host, userName, deviceName);
        return (body.GetProperty("device_id").GetGuid(), body.GetProperty("access_token").GetString()!);
    }

    private static async Task<JsonElement> LinkRawAsync(OidcTestHost host, string userName, string deviceName)
    {
        var codeResponse = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", null, await LoginAsync(host, userName));
        Assert.Equal(HttpStatusCode.Created, codeResponse.StatusCode);
        var code = (await JsonAsync(codeResponse)).GetProperty("code").GetString()!;
        var response = await host.SecureClient().PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = LinkGrant, ["client_id"] = "devicecloud-agent", ["scope"] = "offline_access dc.api",
            ["link_code"] = code, ["device_name"] = deviceName, ["platform"] = "linux",
        }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    private sealed record DeviceRootRow(Guid Id, string Name, Guid? ParentId, NodeState State);

    /// <summary>Real rows by (Space, Device) (only DeviceRoot rows have a DeviceId), whatever their state.</summary>
    private static async Task<IReadOnlyList<DeviceRootRow>> DeviceRootsAsync(OidcTestHost host, Guid space, Guid device)
    {
        await using var connection = new NpgsqlConnection(host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]);
        await connection.OpenAsync();
        await using var select = new NpgsqlCommand(
            "SELECT \"Id\", \"Name\", \"ParentId\", \"State\" FROM storage.nodes WHERE \"SpaceId\" = @s AND \"DeviceId\" = @d AND \"Kind\" = 'DeviceRoot'", connection);
        select.Parameters.AddWithValue("s", space);
        select.Parameters.AddWithValue("d", device);
        var rows = new List<DeviceRootRow>();
        await using var reader = await select.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add(new DeviceRootRow(reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetGuid(2), Enum.Parse<NodeState>(reader.GetString(3))));
        return rows;
    }

    private static Task<Guid> SpaceOfAsync(OidcTestHost host, Guid root) =>
        InScopeAsync(host, async sp => (await sp.GetRequiredService<INodeRepository>().GetAsync(new DomainNodeId(root), default))!.SpaceId.Value);

    private static Task<IReadOnlyList<NodeId>> AllRootsOfAsync(OidcTestHost host, Guid device) =>
        InScopeAsync(host, sp => sp.GetRequiredService<INodeRepository>().ListDeviceRootIdsAsync(new DeviceId(device), default));

    private static async Task<List<(string Action, string Details)>> AuditAsync(OidcTestHost host)
    {
        var entries = await InScopeAsync(host, sp => sp.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync());
        return entries.Select(e => (e.Action, $"{e.NodeId} {e.DetailsJson}")).ToList();
    }

    private static Task<HttpResponseMessage> Folder(OidcTestHost host, string bearer, Guid parent, string name) =>
        SendAsync(host, HttpMethod.Post, $"/api/nodes/{parent}/folders", new { name }, bearer);

    private static async Task SeedFolderAsync(OidcTestHost host, Guid parentId, string name, NodeKind kind = NodeKind.Folder, Guid? device = null) =>
        await InScopeAsync(host, async sp =>
        {
            var nodes = sp.GetRequiredService<INodeRepository>();
            return await sp.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
            {
                var parent = (await nodes.LockParentForInsertAsync(new DomainNodeId(parentId), ct))!;
                var ancestors = (await nodes.GetAncestorsAsync(parent.Id, ct)).Skip(1).Select(a => a.Node).ToList();
                var node = Node.CreateChild(DomainNodeId.New(), kind, NodeName.Create(name), parent, ancestors, 128, device is null ? null : new DeviceId(device.Value), DateTimeOffset.UtcNow);
                await nodes.AddAsync(node, ct);
                return node.Id.Value;
            }, CancellationToken.None);
        });

    private static async Task<Guid> FolderIdAsync(OidcTestHost host, string bearer, Guid parent, string name)
    {
        var response = await Folder(host, bearer, parent, name);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static CurrentPrincipal PrincipalOf(Guid user) =>
        new(DeviceCloud.Identity.Contracts.PrincipalType.User, user, user, DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    /// <summary>A Device writes through the facade of the backup protocol: its Session does not use the Node API (0217, U1).</summary>
    private static Task<FolderResult> DeviceFolderAsync(OidcTestHost host, Guid user, Guid device, Guid parent, string name) =>
        InScopeAsync(host, sp => sp.GetRequiredService<IStorageIngestion>().EnsureFolderPathAsync(
            new CurrentPrincipal(DeviceCloud.Identity.Contracts.PrincipalType.Device, device, user, DeviceCloud.Identity.Contracts.GlobalRole.User, null,
                Guid.NewGuid(), SessionKind.Device), parent, name, default));

    // Escenarios: vincular un Dispositivo; el Dispositivo solo escribe en su DeviceRoot
    [Fact]
    public async Task Linking_a_Device_creates_its_DeviceRoot_under_the_personal_root_audits_it_and_the_Device_writes_only_inside_it()
    {
        await using var host = await StartAsync(await NewDatabaseAsync());
        var (lucia, root) = await LuciaWithSpaceAsync(host);

        var (device, accessToken) = await LinkAsync(host, "lucia", "Móvil de Lucía");

        var space = await SpaceOfAsync(host, root);
        var created = Assert.Single(await DeviceRootsAsync(host, space, device));
        Assert.Equal("Móvil de Lucía", created.Name);
        Assert.Equal(root, created.ParentId);
        var audited = Assert.Single(await AuditAsync(host), a => a.Action == StorageAuditActions.DeviceRootCreated);
        Assert.Contains(device.ToString(), audited.Details);
        Assert.Contains(created.Id.ToString(), audited.Details);

        Assert.IsType<FolderResult.Ok>(await DeviceFolderAsync(host, lucia, device, created.Id, "DCIM"));
        Assert.IsType<FolderResult.Denied>(await DeviceFolderAsync(host, lucia, device, root, "Fuera"));
        var overApi = await Folder(host, accessToken, created.Id, "Otra");
        Assert.Equal(HttpStatusCode.Forbidden, overApi.StatusCode);
        Assert.Equal("session_kind_not_allowed", (await JsonAsync(overApi)).GetProperty("code").GetString());
    }

    // Escenario: nombre ocupado
    [Fact]
    public async Task A_folder_with_the_Device_name_in_the_root_makes_the_DeviceRoot_get_the_suffix_2()
    {
        await using var host = await StartAsync(await NewDatabaseAsync());
        var (_, root) = await LuciaWithSpaceAsync(host);
        Assert.Equal(HttpStatusCode.Created, (await Folder(host, await LoginAsync(host, "lucia"), root, "Móvil de Lucía")).StatusCode);

        var (device, _) = await LinkAsync(host, "lucia", "Móvil de Lucía");

        var created = Assert.Single(await DeviceRootsAsync(host, await SpaceOfAsync(host, root), device));
        Assert.Equal("Móvil de Lucía (2)", created.Name);
    }

    // Escenario: vincular sin Espacio personal
    [Fact]
    public async Task Linking_without_a_personal_Space_creates_the_Space_and_then_the_DeviceRoot_under_its_root()
    {
        await using var host = await StartAsync(await NewDatabaseAsync());
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        Assert.Null(await InScopeAsync(host, sp => sp.GetRequiredService<ISpaceRepository>().FindPersonalAsync(new UserId(lucia), default)));

        var (device, _) = await LinkAsync(host, "lucia", "Móvil de Lucía");

        var space = (await InScopeAsync(host, sp => sp.GetRequiredService<ISpaceRepository>().FindPersonalAsync(new UserId(lucia), default)))!;
        var created = Assert.Single(await DeviceRootsAsync(host, space.Id.Value, device));
        Assert.Equal(space.RootNodeId.Value, created.ParentId);
    }

    // Escenario: destino indicado por un Job (y permiso denegado)
    [Fact]
    public async Task The_facade_creates_the_DeviceRoot_under_the_destination_twice_gives_the_same_Node_and_a_foreign_destination_is_Denied_and_audited()
    {
        await using var host = await StartAsync(await NewDatabaseAsync());
        var (lucia, root) = await LuciaWithSpaceAsync(host);
        var (_, pabloRoot) = await LuciaWithSpaceAsync(host, "pablo");
        var bearer = await LoginAsync(host, "lucia");
        var family = await FolderIdAsync(host, bearer, root, "Familia");
        var backups = await FolderIdAsync(host, bearer, family, "Backups");
        var (deviceId, _) = await LinkAsync(host, "lucia", "Móvil de Lucía");
        // Linking already gave the Device a DeviceRoot in the personal Space; the facade then returns that one wherever the destination is.
        var existing = Assert.Single(await AllRootsOfAsync(host, deviceId));

        var first = await InScopeAsync(host, sp => sp.GetRequiredService<IDeviceRootProvisioning>().EnsureDeviceRootAsync(PrincipalOf(lucia), deviceId, backups, default));
        var second = await InScopeAsync(host, sp => sp.GetRequiredService<IDeviceRootProvisioning>().EnsureDeviceRootAsync(PrincipalOf(lucia), deviceId, backups, default));
        var denied = await InScopeAsync(host, sp => sp.GetRequiredService<IDeviceRootProvisioning>().EnsureDeviceRootAsync(PrincipalOf(lucia), deviceId, pabloRoot, default));

        Assert.Equal(new DeviceRootResult.Ok(existing.Value), first);
        Assert.Equal(first, second);
        Assert.IsType<DeviceRootResult.Denied>(denied);
        Assert.Single(await AuditAsync(host), a => a.Action == StorageAuditActions.AccessDenied && a.Details.Contains(pabloRoot.ToString()));
    }

    [Fact]
    public async Task The_facade_creates_a_DeviceRoot_under_a_folder_of_a_shared_Space_where_the_Device_has_none()
    {
        await using var host = await StartAsync(await NewDatabaseAsync());
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        var created = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Familia", ownerUserId = lucia }, await LoginAsync(host, "root"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var sharedRoot = (await JsonAsync(created)).GetProperty("rootNodeId").GetGuid();
        var backups = await FolderIdAsync(host, await LoginAsync(host, "lucia"), sharedRoot, "Backups");
        var (deviceId, _) = await LinkAsync(host, "lucia", "Móvil de Lucía");

        var first = await InScopeAsync(host, sp => sp.GetRequiredService<IDeviceRootProvisioning>().EnsureDeviceRootAsync(PrincipalOf(lucia), deviceId, backups, default));
        var second = await InScopeAsync(host, sp => sp.GetRequiredService<IDeviceRootProvisioning>().EnsureDeviceRootAsync(PrincipalOf(lucia), deviceId, backups, default));

        var ok = Assert.IsType<DeviceRootResult.Ok>(first);
        Assert.Equal(first, second);
        var node = (await InScopeAsync(host, sp => sp.GetRequiredService<INodeRepository>().GetAsync(new DomainNodeId(ok.DeviceRootNodeId), default)))!;
        Assert.Equal(backups, node.ParentId!.Value.Value);
        Assert.Equal(2, (await AllRootsOfAsync(host, deviceId)).Count); // one per Space
    }

    // Escenario: Dispositivo ajeno
    [Fact]
    public async Task The_facade_is_Denied_for_a_Device_of_another_user()
    {
        await using var host = await StartAsync(await NewDatabaseAsync());
        var (lucia, luciaRoot) = await LuciaWithSpaceAsync(host);
        await LuciaWithSpaceAsync(host, "pablo");
        var (pabloDevice, _) = await LinkAsync(host, "pablo", "Móvil de Pablo");

        var result = await InScopeAsync(host, sp => sp.GetRequiredService<IDeviceRootProvisioning>().EnsureDeviceRootAsync(PrincipalOf(lucia), pabloDevice, luciaRoot, default));

        Assert.IsType<DeviceRootResult.Denied>(result);
        Assert.Single(await AllRootsOfAsync(host, pabloDevice));
    }

    // Escenario: evento perdido
    [Fact]
    public async Task A_Device_without_DeviceRoot_gets_one_when_the_Host_restarts()
    {
        var connectionString = await NewDatabaseAsync();
        Guid device;
        Guid root;
        await using (var first = await StartAsync(connectionString))
        {
            (_, root) = await LuciaWithSpaceAsync(first);
            (device, _) = await LinkAsync(first, "lucia", "Móvil de Lucía");
            Assert.Single(await AllRootsOfAsync(first, device));
        }
        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var delete = new NpgsqlCommand(
                "DELETE FROM storage.node_closure WHERE \"DescendantId\" IN (SELECT \"Id\" FROM storage.nodes WHERE \"DeviceId\" IS NOT NULL); DELETE FROM storage.nodes WHERE \"DeviceId\" IS NOT NULL;", connection);
            await delete.ExecuteNonQueryAsync();
        }

        await using var restarted = await StartAsync(connectionString);

        var recreated = Assert.Single(await DeviceRootsAsync(restarted, await SpaceOfAsync(restarted, root), device));
        Assert.Equal("Móvil de Lucía", recreated.Name);
        Assert.Equal(1, (await AuditAsync(restarted)).Count(a => a.Action == StorageAuditActions.DeviceRootCreated && a.Details.Contains(recreated.Id.ToString())));
    }

    // Escenario: DeviceRoot en la papelera
    [Fact]
    public async Task A_trashed_DeviceRoot_is_not_recreated_by_the_reconciliation_and_EnsureDeviceRoot_answers_device_root_in_trash()
    {
        await using var host = await StartAsync(await NewDatabaseAsync());
        var (lucia, root) = await LuciaWithSpaceAsync(host);
        var (device, _) = await LinkAsync(host, "lucia", "Móvil de Lucía");
        var deviceRoot = Assert.Single(await AllRootsOfAsync(host, device));
        var space = await SpaceOfAsync(host, root);
        await InScopeAsync(host, async sp =>
        {
            var nodes = sp.GetRequiredService<INodeRepository>();
            return await sp.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
            {
                await nodes.LockTreeAsync(new SpaceId(space), ct);
                await nodes.LockSubtreeForUpdateAsync(deviceRoot, ct);
                return await nodes.TrashSubtreeAsync(deviceRoot, PrincipalRef.ForUser(new UserId(lucia)), DateTimeOffset.UtcNow, ct);
            }, CancellationToken.None);
        });

        var created = await InScopeAsync(host, sp => sp.GetRequiredService<DeviceRoots>().ReconcileAsync(default));
        var result = await InScopeAsync(host, sp => sp.GetRequiredService<IDeviceRootProvisioning>().EnsureDeviceRootAsync(PrincipalOf(lucia), device, root, default));

        Assert.Equal(0, created);
        Assert.Equal(new DeviceRootResult.Invalid("device_root_in_trash"), result);
        Assert.Equal(NodeState.Trashed, (await DeviceRootsAsync(host, space, device)).Single().State);
    }


    // Escenario: DeviceRoot movido dentro del Espacio (Q44)
    [Fact]
    public async Task A_moved_DeviceRoot_is_still_the_one_of_the_Device_and_neither_the_reconciliation_nor_EnsureDeviceRoot_create_another()
    {
        await using var host = await StartAsync(await NewDatabaseAsync());
        var (lucia, root) = await LuciaWithSpaceAsync(host);
        var (device, _) = await LinkAsync(host, "lucia", "Móvil de Lucía");
        var deviceRoot = Assert.Single(await AllRootsOfAsync(host, device));
        var space = await SpaceOfAsync(host, root);
        var backups = await FolderIdAsync(host, await LoginAsync(host, "lucia"), root, "Backups");
        await InScopeAsync(host, async sp =>
        {
            var nodes = sp.GetRequiredService<INodeRepository>();
            return await sp.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
            {
                await nodes.LockTreeAsync(new SpaceId(space), ct);
                await nodes.MoveAsync(deviceRoot, new DomainNodeId(backups), NodeName.Create("Móvil de Lucía"), ct);
                return 0;
            }, CancellationToken.None);
        });
        var auditedBefore = (await AuditAsync(host)).Count(a => a.Action == StorageAuditActions.DeviceRootCreated);

        var created = await InScopeAsync(host, sp => sp.GetRequiredService<DeviceRoots>().ReconcileAsync(default));
        var ensured = await InScopeAsync(host, sp => sp.GetRequiredService<DeviceRoots>().EnsureAsync(device, null, null, default));

        Assert.Equal(0, created);
        Assert.Equal(deviceRoot.Value, ensured.NodeId);
        Assert.False(ensured.Created);
        Assert.Equal(deviceRoot, Assert.Single(await AllRootsOfAsync(host, device)));
        Assert.Equal(auditedBefore, (await AuditAsync(host)).Count(a => a.Action == StorageAuditActions.DeviceRootCreated));
        Assert.Equal(backups, (await DeviceRootsAsync(host, space, device)).Single().ParentId);
        Assert.IsType<FolderResult.Ok>(await DeviceFolderAsync(host, lucia, device, deviceRoot.Value, "DCIM"));
        Assert.IsType<FolderResult.Denied>(await DeviceFolderAsync(host, lucia, device, backups, "Fuera"));
    }

    // Escenario: revincular no duplica el DeviceRoot (Q34). Se llega a relink_required por reutilización del refresh token (Gherkin) o por force-relink.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Relinking_keeps_the_same_Device_and_DeviceRoot_audits_no_new_creation_and_the_Device_writes_in_it(bool byRefreshTokenReuse)
    {
        var clock = new AdjustableClock();
        await using var host = await StartAsync(await NewDatabaseAsync(), clock);
        var (lucia, root) = await LuciaWithSpaceAsync(host);
        var linked = await LinkRawAsync(host, "lucia", "Móvil de Lucía");
        var device = linked.GetProperty("device_id").GetGuid();
        var deviceRoot = Assert.Single(await AllRootsOfAsync(host, device));
        var bearer = await LoginAsync(host, "lucia");
        if (byRefreshTokenReuse)
        {
            var old = linked.GetProperty("refresh_token").GetString()!;
            Task<HttpResponseMessage> Refresh() => host.SecureClient().PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token", ["client_id"] = "devicecloud-agent", ["refresh_token"] = old,
            }));
            Assert.Equal(HttpStatusCode.OK, (await Refresh()).StatusCode);
            clock.Advance(TimeSpan.FromSeconds(11));
            Assert.Equal(HttpStatusCode.BadRequest, (await Refresh()).StatusCode);
        }
        else
        {
            Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(host, HttpMethod.Post, $"/api/devices/{device}/force-relink", null, bearer)).StatusCode);
        }
        var createdBefore = (await AuditAsync(host)).Count(a => a.Action == StorageAuditActions.DeviceRootCreated);

        var codeResponse = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", new { deviceId = device }, bearer);
        Assert.Equal(HttpStatusCode.Created, codeResponse.StatusCode);
        var relinked = await host.SecureClient().PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = LinkGrant, ["client_id"] = "devicecloud-agent", ["scope"] = "offline_access dc.api",
            ["link_code"] = (await JsonAsync(codeResponse)).GetProperty("code").GetString()!, ["device_name"] = "Otro", ["platform"] = "linux",
        }));
        Assert.Equal(HttpStatusCode.OK, relinked.StatusCode);
        var body = await JsonAsync(relinked);
        var reconciled = await InScopeAsync(host, sp => sp.GetRequiredService<DeviceRoots>().ReconcileAsync(default));

        Assert.Equal(device, body.GetProperty("device_id").GetGuid());
        Assert.Equal(0, reconciled);
        Assert.Equal(deviceRoot, Assert.Single(await AllRootsOfAsync(host, device)));
        Assert.Equal(createdBefore, (await AuditAsync(host)).Count(a => a.Action == StorageAuditActions.DeviceRootCreated));
        Assert.IsType<FolderResult.Ok>(await DeviceFolderAsync(host, lucia, device, deviceRoot.Value, "DCIM"));
        Assert.Equal(root, (await DeviceRootsAsync(host, await SpaceOfAsync(host, root), device)).Single().ParentId);
    }

    // Carrera: tres EnsureAsync simultáneos del mismo Dispositivo
    [Fact]
    public async Task Three_simultaneous_EnsureAsync_of_the_same_Device_return_the_same_Node_without_exception_and_leave_one_row_and_one_audit()
    {
        await using var host = await StartAsync(await NewDatabaseAsync());
        var (_, root) = await LuciaWithSpaceAsync(host);
        var (device, _) = await LinkAsync(host, "lucia", "Móvil de Lucía");
        await DeleteDeviceRootsAsync(host);

        Task<DeviceRootEnsured> Ensure() => Task.Run(() => InScopeAsync(host, sp => sp.GetRequiredService<DeviceRoots>().EnsureAsync(device, null, null, default)));
        var results = await Task.WhenAll(Ensure(), Ensure(), Ensure()).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Single(results.Select(r => r.NodeId).Distinct());
        Assert.Equal(1, results.Count(r => r.Created));
        var only = Assert.Single(await DeviceRootsAsync(host, await SpaceOfAsync(host, root), device));
        Assert.Equal(results[0].NodeId, only.Id);
        Assert.Equal("Móvil de Lucía", only.Name);
        Assert.Equal(1, (await AuditAsync(host)).Count(a => a.Action == StorageAuditActions.DeviceRootCreated && a.Details.Contains(only.Id.ToString())));
    }

    // FindAnyAsync prefiere el DeviceRoot activo si hay uno activo y otro en la papelera
    [Fact]
    public async Task FindAnyAsync_prefers_the_active_DeviceRoot_when_the_Device_has_an_active_and_a_trashed_one()
    {
        await using var host = await StartAsync(await NewDatabaseAsync());
        var (lucia, root) = await LuciaWithSpaceAsync(host);
        var (device, _) = await LinkAsync(host, "lucia", "Móvil de Lucía");
        var space = await SpaceOfAsync(host, root);
        var first = Assert.Single(await AllRootsOfAsync(host, device));
        await InScopeAsync(host, async sp =>
        {
            var nodes = sp.GetRequiredService<INodeRepository>();
            return await sp.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
            {
                await nodes.LockTreeAsync(new SpaceId(space), ct);
                await nodes.LockSubtreeForUpdateAsync(first, ct);
                return await nodes.TrashSubtreeAsync(first, PrincipalRef.ForUser(new UserId(lucia)), DateTimeOffset.UtcNow, ct);
            }, CancellationToken.None);
        });
        await SeedFolderAsync(host, root, "Segundo", NodeKind.DeviceRoot, device);

        var found = await InScopeAsync(host, sp => sp.GetRequiredService<IDeviceRootRepository>().FindAnyAsync(new SpaceId(space), new DeviceId(device), default));

        Assert.Equal(2, (await DeviceRootsAsync(host, space, device)).Count);
        Assert.NotNull(found);
        Assert.Equal(NodeState.Active, found!.State);
        Assert.NotEqual(first, found.Id);
    }

    // Carrera: reconciliación concurrente con el manejador
    [Fact]
    public async Task A_reconciliation_running_with_the_handler_leaves_one_DeviceRoot_per_Device()
    {
        await using var host = await StartAsync(await NewDatabaseAsync());
        var (lucia, root) = await LuciaWithSpaceAsync(host);
        var devices = new List<Guid>();
        for (var i = 0; i < 3; i++)
            devices.Add((await LinkAsync(host, "lucia", $"Equipo {i}")).DeviceId);
        await DeleteDeviceRootsAsync(host);

        var tasks = new List<Task>
        {
            Task.Run(() => InScopeAsync(host, sp => sp.GetRequiredService<DeviceRoots>().ReconcileAsync(default))),
            Task.Run(() => InScopeAsync(host, sp => sp.GetRequiredService<DeviceRoots>().ReconcileAsync(default))),
        };
        tasks.AddRange(devices.Select(d => Task.Run(() => InScopeAsync(host, async sp =>
        {
            await sp.GetRequiredService<IIdentityEventHandler<DeviceLinked>>().HandleAsync(new DeviceLinked(d, lucia, "linux"), default);
            return 0;
        }))));
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(60));

        var space = await SpaceOfAsync(host, root);
        foreach (var device in devices)
            Assert.Single(await DeviceRootsAsync(host, space, device));
        Assert.Equal(6, (await AuditAsync(host)).Count(a => a.Action == StorageAuditActions.DeviceRootCreated)); // 3 at link + 3 recreated
    }

    private async Task DeleteDeviceRootsAsync(OidcTestHost host)
    {
        var connectionString = host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var delete = new NpgsqlCommand(
            "DELETE FROM storage.node_closure WHERE \"DescendantId\" IN (SELECT \"Id\" FROM storage.nodes WHERE \"DeviceId\" IS NOT NULL); DELETE FROM storage.nodes WHERE \"DeviceId\" IS NOT NULL;", connection);
        await delete.ExecuteNonQueryAsync();
    }
}
