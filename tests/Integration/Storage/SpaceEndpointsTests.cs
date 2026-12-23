using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Infrastructure.Setup;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issues 0050 and 0051: the Space endpoints and the personal Spaces, with the real Host, PostgreSQL and the principals of E1
/// (ADR-0017, integration layer).
/// </summary>
public sealed class SpaceEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private sealed class CodeOutput : IInstallationCodeOutput
    {
        public ConcurrentQueue<string> Codes { get; } = new();
        public void Write(string code) => Codes.Enqueue(code);
    }

    private async Task<string> NewDatabaseAsync()
    {
        var database = $"spaces_{Guid.NewGuid():N}";
        await using var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres"));
        await admin.OpenAsync();
        await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
        await create.ExecuteNonQueryAsync();
        return fixture.ConnectionStringFor(database);
    }

    private static Task<OidcTestHost> StartAsync(string connectionString, Action<IServiceCollection>? configure = null) =>
        OidcTestHost.StartAsync(connectionString, harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" }, configureServices: configure);

    private async Task<OidcTestHost> StartAsync() => await StartAsync(await NewDatabaseAsync());

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString()!;

    private sealed record AuditRow(string Action, string Outcome, string? TargetId, string? Principal);

    private static async Task<List<AuditRow>> AuditAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var audit = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
        return (await audit.Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync())
            .Select(e =>
            {
                var json = JsonDocument.Parse(e.DetailsJson).RootElement;
                return new AuditRow(e.Action, json.GetProperty("outcome").GetString()!, json.TryGetProperty("targetId", out var t) ? t.GetString() : null, e.PrincipalType);
            }).ToList();
    }

    private static async Task<T> WithScopeAsync<T>(OidcTestHost host, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private static Task<HttpResponseMessage> CreateSpace(OidcTestHost host, string bearer, string name, Guid owner) =>
        SendAsync(host, HttpMethod.Post, "/api/spaces", new { name, ownerUserId = owner }, bearer);

    private static Task<Space?> PersonalOf(OidcTestHost host, Guid user) =>
        WithScopeAsync(host, sp => sp.GetRequiredService<ISpaceRepository>().FindPersonalAsync(new UserId(user), default));

    // ---- 0050 ----------------------------------------------------------------------------------------------------------------

    // Escenario: el superadmin crea un Espacio
    [Fact]
    public async Task The_superadmin_creates_a_Space_with_the_defaults_and_it_is_audited()
    {
        await using var host = await StartAsync();
        var root = await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);

        var response = await CreateSpace(host, await LoginAsync(host, "root"), "Familia", lucia.Value);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal("Familia", body.GetProperty("name").GetString());
        Assert.Equal("shared", body.GetProperty("kind").GetString());
        Assert.Equal(10, body.GetProperty("versioning").GetProperty("maxVersions").GetInt32());
        Assert.Equal(90, body.GetProperty("versioning").GetProperty("maxAgeDays").GetInt32());
        Assert.Equal(30, body.GetProperty("trashDays").GetInt32());
        var rootNode = await WithScopeAsync(host, sp => sp.GetRequiredService<INodeRepository>().GetAsync(new NodeId(body.GetProperty("rootNodeId").GetGuid()), default));
        Assert.Equal("Familia", rootNode!.Name.Value);
        Assert.Contains(await AuditAsync(host), a => a.Action == "storage.space.created" && a.Outcome == "Succeeded");
        Assert.Equal(root.Value, (await WithScopeAsync(host, sp => sp.GetRequiredService<ISpaceRepository>()
            .GetAsync(new SpaceId(body.GetProperty("id").GetGuid()), default)))!.CreatedByUserId!.Value.Value);
    }

    // Escenario: un admin crea un Espacio para un user / para otro admin
    [Fact]
    public async Task An_admin_creates_for_a_user_but_not_for_another_admin()
    {
        await using var host = await StartAsync();
        var ana = await SeedUserAsync(host, "ana", IdentityRole.Admin);
        var otto = await SeedUserAsync(host, "otto", IdentityRole.Admin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        await AssignAsync(host, ana, lucia); // issue 0081: an admin creates Spaces only for its assigned users
        var bearer = await LoginAsync(host, "ana");

        Assert.Equal(HttpStatusCode.Created, (await CreateSpace(host, bearer, "Familia", lucia.Value)).StatusCode);
        var denied = await CreateSpace(host, bearer, "Otros", otto.Value);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("space_not_manageable", await CodeAsync(denied));
        Assert.Contains(await AuditAsync(host), a => a.Action == "storage.access.denied" && a.Outcome == "Denied");
    }

    // Escenario: un user intenta crear un Espacio
    [Fact]
    public async Task A_user_cannot_create_a_Space()
    {
        await using var host = await StartAsync();
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);

        var response = await CreateSpace(host, await LoginAsync(host, "lucia"), "Familia", lucia.Value);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains(await AuditAsync(host), a => a.Action == "storage.access.denied");
    }

    // Escenario: un Token intenta crear un Espacio (una Sesión no interactiva del superadmin)
    [Fact]
    public async Task A_non_interactive_session_of_the_superadmin_cannot_create_a_Space()
    {
        await using var host = await StartAsync();
        var root = await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        var bearer = await host.MintAsync("oauth_client", userId: root.Value, role: "superadmin");

        var response = await CreateSpace(host, bearer, "Familia", lucia.Value);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("interactive_session_required", await CodeAsync(response));
    }

    // Escenario: nombre ocupado
    [Fact]
    public async Task A_name_differing_only_in_case_is_409_space_name_taken()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        var bearer = await LoginAsync(host, "root");
        await CreateSpace(host, bearer, "Familia", lucia.Value);

        var response = await CreateSpace(host, bearer, "FAMILIA", lucia.Value);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("space_name_taken", await CodeAsync(response));
    }

    // Escenario: propietario desactivado o inexistente
    [Fact]
    public async Task A_deactivated_owner_is_409_and_an_unknown_one_is_404()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var gone = await SeedUserAsync(host, "gone", IdentityRole.User);
        var bearer = await LoginAsync(host, "root");
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(host, HttpMethod.Post, $"/api/admin/users/{gone.Value}/deactivate", null, bearer)).StatusCode);

        var inactive = await CreateSpace(host, bearer, "A", gone.Value);
        var unknown = await CreateSpace(host, bearer, "B", Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Conflict, inactive.StatusCode);
        Assert.Equal("owner_not_active", await CodeAsync(inactive));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("owner_not_found", await CodeAsync(unknown));
    }

    // Escenarios: lectura por la propietaria / por un usuario ajeno
    [Fact]
    public async Task The_owner_reads_the_Space_and_an_unrelated_user_is_denied()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        await SeedUserAsync(host, "pablo", IdentityRole.User);
        var created = await JsonAsync(await CreateSpace(host, await LoginAsync(host, "root"), "Familia", lucia.Value));
        var id = created.GetProperty("id").GetGuid();

        var own = await SendAsync(host, HttpMethod.Get, $"/api/spaces/{id}", null, await LoginAsync(host, "lucia"));
        var foreign = await SendAsync(host, HttpMethod.Get, $"/api/spaces/{id}", null, await LoginAsync(host, "pablo"));

        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        var body = await JsonAsync(own);
        Assert.Equal(0, body.GetProperty("usedBytes").GetInt64());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("quotaBytes").ValueKind);
        Assert.Equal(10, body.GetProperty("versioning").GetProperty("maxVersions").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal("space_not_found", await CodeAsync(foreign));
        Assert.Contains(await AuditAsync(host), a => a.Action == "storage.access.denied");
    }

    // Escenario: cuota inválida (y flujo feliz de cuota, nombre, propietario y listado)
    [Fact]
    public async Task Quota_update_owner_change_and_listing_work_end_to_end()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        var pablo = await SeedUserAsync(host, "pablo", IdentityRole.User);
        var bearer = await LoginAsync(host, "root");
        var id = (await JsonAsync(await CreateSpace(host, bearer, "Familia", lucia.Value))).GetProperty("id").GetGuid();

        var negative = await SendAsync(host, HttpMethod.Put, $"/api/spaces/{id}/quota", new { quotaBytes = -5 }, bearer);
        Assert.Equal(HttpStatusCode.BadRequest, negative.StatusCode);
        Assert.Equal("invalid_quota", await CodeAsync(negative));
        var quota = await SendAsync(host, HttpMethod.Put, $"/api/spaces/{id}/quota", new { quotaBytes = 2000 }, bearer);
        Assert.Equal(HttpStatusCode.NoContent, quota.StatusCode);
        var detail = await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/spaces/{id}", null, bearer));
        Assert.Equal(2000, detail.GetProperty("quotaBytes").GetInt64());
        var usage = detail.GetProperty("usage");
        Assert.Equal(0, usage.GetProperty("usedBytes").GetInt64());
        Assert.Equal(2000, usage.GetProperty("quotaBytes").GetInt64());
        Assert.Equal(0, usage.GetProperty("percent").GetDouble());

        var luciaBearer = await LoginAsync(host, "lucia");
        var patched = await SendAsync(host, new HttpMethod("PATCH"), $"/api/spaces/{id}", new { name = "Casa", trashDays = 45 }, luciaBearer);
        Assert.Equal(HttpStatusCode.NoContent, patched.StatusCode);
        var patchedBody = await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/spaces/{id}", null, luciaBearer));
        Assert.Equal("Casa", patchedBody.GetProperty("name").GetString());
        var rootNode = await WithScopeAsync(host, sp => sp.GetRequiredService<INodeRepository>().GetAsync(new NodeId(patchedBody.GetProperty("rootNodeId").GetGuid()), default));
        Assert.Equal("Casa", rootNode!.Name.Value);

        var owner = await SendAsync(host, HttpMethod.Put, $"/api/spaces/{id}/owner", new { ownerUserId = pablo.Value }, bearer);
        Assert.Equal(HttpStatusCode.NoContent, owner.StatusCode);
        Assert.Equal(pablo.Value, (await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/spaces/{id}", null, bearer))).GetProperty("ownerUserId").GetGuid());
        var listed = await JsonAsync(await SendAsync(host, HttpMethod.Get, "/api/spaces", null, await LoginAsync(host, "pablo")));
        Assert.Equal("Casa", Assert.Single(listed.EnumerateArray()).GetProperty("name").GetString());

        var actions = (await AuditAsync(host)).Select(a => a.Action).ToList();
        Assert.Contains("storage.quota.changed", actions);
        Assert.Contains("storage.space.updated", actions);
        Assert.Contains("storage.space.owner_changed", actions);
    }

    // Finding 4: filters and ownerInactiveSince of GET /api/spaces
    [Fact]
    public async Task Listing_filters_by_owner_and_owner_inactive_and_validates_the_owner_of_create()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        var pablo = await SeedUserAsync(host, "pablo", IdentityRole.User);
        var bearer = await LoginAsync(host, "root");
        await CreateSpace(host, bearer, "Familia", lucia.Value);
        await CreateSpace(host, bearer, "Fotos", pablo.Value);
        await WithScopeAsync(host, async sp =>
        {
            var db = sp.GetRequiredService<DeviceCloud.Storage.Infrastructure.Persistence.StorageDbContext>();
            await db.Database.ExecuteSqlRawAsync("UPDATE storage.spaces SET \"OwnerInactiveSince\" = now() WHERE \"Name\" = 'Fotos'");
            return 0;
        });

        var byOwner = await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/spaces?ownerUserId={lucia.Value}", null, bearer));
        var inactive = await JsonAsync(await SendAsync(host, HttpMethod.Get, "/api/spaces?ownerInactive=true", null, bearer));
        var active = await JsonAsync(await SendAsync(host, HttpMethod.Get, "/api/spaces?ownerInactive=false", null, bearer));
        var missing = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "X" }, bearer);

        Assert.Equal("Familia", Assert.Single(byOwner.EnumerateArray()).GetProperty("name").GetString());
        var item = Assert.Single(inactive.EnumerateArray());
        Assert.Equal("Fotos", item.GetProperty("name").GetString());
        Assert.NotEqual(JsonValueKind.Null, item.GetProperty("ownerInactiveSince").ValueKind);
        Assert.Equal("Familia", Assert.Single(active.EnumerateArray()).GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal("invalid_owner", await CodeAsync(missing));
    }

    // Finding 5: a concurrent update is 409 concurrent_update (decision local)
    [Fact]
    public async Task A_concurrent_update_is_409_concurrent_update()
    {
        await using var host = await StartAsync(await NewDatabaseAsync(), s =>
        {
            var inner = s.Single(d => d.ServiceType == typeof(ISpaceRepository));
            s.Remove(inner);
            s.AddScoped<ISpaceRepository>(sp => new ConflictingRepository(
                (ISpaceRepository)ActivatorUtilities.CreateInstance(sp, inner.ImplementationType!)));
        });
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        var bearer = await LoginAsync(host, "root");
        var id = (await JsonAsync(await CreateSpace(host, bearer, "Familia", lucia.Value))).GetProperty("id").GetGuid();

        var response = await SendAsync(host, new HttpMethod("PATCH"), $"/api/spaces/{id}", new { trashDays = 45 }, bearer);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("concurrent_update", await CodeAsync(response));
    }

    private sealed class ConflictingRepository(ISpaceRepository inner) : ISpaceRepository
    {
        public Task<Space?> GetAsync(SpaceId id, CancellationToken ct) => inner.GetAsync(id, ct);
        public Task<Space?> GetForUpdateAsync(SpaceId id, CancellationToken ct) => inner.GetForUpdateAsync(id, ct);
        public Task<SpaceState?> LockStateSharedAsync(SpaceId id, CancellationToken ct) => inner.LockStateSharedAsync(id, ct);
        public Task<Space?> FindPersonalAsync(UserId owner, CancellationToken ct) => inner.FindPersonalAsync(owner, ct);
        public Task<bool> NameExistsAsync(string normalizedName, CancellationToken ct) => inner.NameExistsAsync(normalizedName, ct);
        public Task<IReadOnlyList<Space>> ListAsync(SpaceQuery query, CancellationToken ct) => inner.ListAsync(query, ct);
        public Task AddAsync(Space space, Node root, CancellationToken ct) => inner.AddAsync(space, root, ct);
        public Task UpdateAsync(Space space, CancellationToken ct) => throw new StorageConcurrencyException("forced");
        public Task RemoveAsync(SpaceId id, CancellationToken ct) => inner.RemoveAsync(id, ct);
    }

    // ---- 0051 ----------------------------------------------------------------------------------------------------------------

    // Escenario: alta de usuario por el superadmin
    [Fact]
    public async Task Creating_a_user_creates_the_personal_Space_UserQuota_and_audit()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var bearer = await LoginAsync(host, "root");

        var response = await SendAsync(host, HttpMethod.Post, "/api/admin/users", new { userName = "lucia", displayName = "Lucía", role = "user" }, bearer);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var luciaId = (await JsonAsync(response)).GetProperty("user").GetProperty("id").GetGuid();
        var space = await PersonalOf(host, luciaId);
        Assert.NotNull(space);
        Assert.Equal("lucia", space.Name.Value);
        Assert.Null(space.QuotaBytes);
        Assert.NotNull(await WithScopeAsync(host, sp => sp.GetRequiredService<IUserQuotaRepository>().GetAsync(new UserId(luciaId), default)));
        Assert.Contains(await AuditAsync(host), a => a.Action == "storage.personal_space.created" && string.Equals(a.Principal, "System", StringComparison.OrdinalIgnoreCase));
    }

    // Escenario: primer arranque
    [Fact]
    public async Task The_setup_wizard_superadmin_gets_the_personal_Space_admin()
    {
        var output = new CodeOutput();
        await using var host = await StartAsync(await NewDatabaseAsync(), s => s.AddSingleton<IInstallationCodeOutput>(output));
        var client = host.Factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/setup",
            new { installationCode = output.Codes.Last(), userName = "admin", displayName = "Administrador", password = Password });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var spaces = await WithScopeAsync(host, sp => sp.GetRequiredService<ISpaceRepository>().ListAsync(new SpaceQuery(), default));
        var space = Assert.Single(spaces);
        Assert.Equal("admin", space.Name.Value);
        Assert.Equal(SpaceKind.Personal, space.Kind);
    }

    // Escenario: choque de nombre con un Espacio compartido
    [Fact]
    public async Task A_shared_Space_named_lucia_makes_the_personal_Space_lucia_personal()
    {
        await using var host = await StartAsync();
        var root = await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var bearer = await LoginAsync(host, "root");
        Assert.Equal(HttpStatusCode.Created, (await CreateSpace(host, bearer, "lucia", root.Value)).StatusCode);

        var created = await SendAsync(host, HttpMethod.Post, "/api/admin/users", new { userName = "lucia", displayName = "Lucía", role = "user" }, bearer);

        var space = await PersonalOf(host, (await JsonAsync(created)).GetProperty("user").GetProperty("id").GetGuid());
        Assert.Equal("lucia-personal", space!.Name.Value);
    }

    // Escenarios: evento duplicado, propietario fijo y lectura ajena
    [Fact]
    public async Task A_duplicate_event_adds_nothing_the_owner_is_fixed_and_a_stranger_is_denied()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        await SeedUserAsync(host, "pablo", IdentityRole.User);
        var bearer = await LoginAsync(host, "root");
        var created = await SendAsync(host, HttpMethod.Post, "/api/admin/users", new { userName = "lucia", displayName = "Lucía", role = "user" }, bearer);
        var luciaId = (await JsonAsync(created)).GetProperty("user").GetProperty("id").GetGuid();
        var space = (await PersonalOf(host, luciaId))!;

        await WithScopeAsync(host, async sp =>
        {
            await new UserCreatedHandler(sp.GetRequiredService<PersonalSpaces>()).HandleAsync(
                new DeviceCloud.Identity.Contracts.UserCreated(luciaId, DeviceCloud.Identity.Contracts.GlobalRole.User, null), default);
            return 0;
        });
        var change = await SendAsync(host, HttpMethod.Put, $"/api/spaces/{space.Id.Value}/owner", new { ownerUserId = Guid.NewGuid() }, bearer);
        var stranger = await SendAsync(host, HttpMethod.Get, $"/api/spaces/{space.Id.Value}", null, await LoginAsync(host, "pablo"));

        Assert.Single(await WithScopeAsync(host, sp => sp.GetRequiredService<ISpaceRepository>().ListAsync(new SpaceQuery(), default)));
        Assert.Equal(HttpStatusCode.Conflict, change.StatusCode);
        Assert.Equal("personal_space_owner_fixed", await CodeAsync(change));
        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
        Assert.Equal("space_not_found", await CodeAsync(stranger));
    }

    // Escenarios: evento perdido + reinicio, usuario Deactivated, reactivación
    [Fact]
    public async Task A_restart_creates_the_missing_Space_and_a_deactivated_user_gets_none_until_reactivated()
    {
        var database = await NewDatabaseAsync();
        Guid lucia;
        await using (var first = await StartAsync(database))
        {
            await SeedUserAsync(first, "root", IdentityRole.Superadmin); // seeded directly: no UserCreated event
            lucia = (await SeedUserAsync(first, "lucia", IdentityRole.User)).Value;
            Assert.Null(await PersonalOf(first, lucia));
        }

        await using var host = await StartAsync(database);
        var space = await PersonalOf(host, lucia);
        Assert.Equal("lucia", space!.Name.Value);

        var bearer = await LoginAsync(host, "root");
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(host, HttpMethod.Post, $"/api/admin/users/{lucia}/deactivate", null, bearer)).StatusCode);
        await WithScopeAsync(host, async sp =>
        {
            await sp.GetRequiredService<ISpaceRepository>().RemoveAsync(space.Id, default);
            return await sp.GetRequiredService<PersonalSpaces>().ReconcileAsync(default);
        });
        Assert.Null(await PersonalOf(host, lucia));

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(host, HttpMethod.Post, $"/api/admin/users/{lucia}/reactivate", null, bearer)).StatusCode);
        // Since 0067 the UserReactivated handler creates it at once; the reconciliation finds nothing left to do.
        var recreated = await WithScopeAsync(host, sp => sp.GetRequiredService<PersonalSpaces>().ReconcileAsync(default));

        Assert.Equal(0, recreated);
        Assert.NotEqual(space.Id, (await PersonalOf(host, lucia))!.Id);
    }
}
