using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>Issue 0069: reassigning the Spaces of a deactivated user, with the real Host, the real events of Identity and PostgreSQL.</summary>
public sealed class ReassignUserSpacesEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private async Task<(OidcTestHost Host, string ConnectionString)> StartAsync(Action<IServiceCollection>? configureServices = null)
    {
        var database = $"reassign_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var connectionString = fixture.ConnectionStringFor(database);
        return (await OidcTestHost.StartAsync(connectionString, harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" }, configureServices: configureServices), connectionString);
    }

    private static async Task<T> WithScopeAsync<T>(OidcTestHost host, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private sealed record World(OidcTestHost Host, string ConnectionString, string Root, Guid Lucia, Guid Pablo, Guid PersonalId, Guid Trips, Guid TripsRoot);

    private static CurrentPrincipal AsUser(Guid user) => new(DeviceCloud.Identity.Contracts.PrincipalType.User, user, user, DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    /// <summary>"lucia" owns her personal Space and "Viajes" (active, not yet deactivated); "pablo" is a plain user.</summary>
    private async Task<World> SeedAsync(Action<IServiceCollection>? configureServices = null)
    {
        var (host, connectionString) = await StartAsync(configureServices);
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        var pablo = (await SeedUserAsync(host, "pablo", IdentityRole.User)).Value;
        var personal = (await WithScopeAsync(host, sp => sp.GetRequiredService<PersonalSpaces>().EnsureAsync(lucia, default)))!;
        var root = await LoginAsync(host, "root");
        var created = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Viajes", ownerUserId = lucia }, root);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await JsonAsync(created);
        return new World(host, connectionString, root, lucia, pablo, personal.Id.Value, body.GetProperty("id").GetGuid(), body.GetProperty("rootNodeId").GetGuid());
    }

    private static Task<HttpResponseMessage> Deactivate(World w) => SendAsync(w.Host, HttpMethod.Post, $"/api/admin/users/{w.Lucia}/deactivate", null, w.Root);

    private static Task<HttpResponseMessage> Reassign(World w, string bearer, Guid from, Guid to) =>
        SendAsync(w.Host, HttpMethod.Post, $"/api/admin/users/{from}/spaces/reassign", new { toUserId = to }, bearer);

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString()!;

    private static Task<Space?> GetSpace(OidcTestHost host, Guid id) =>
        WithScopeAsync(host, sp => sp.GetRequiredService<ISpaceRepository>().GetAsync(new SpaceId(id), default));

    private static async Task<List<(string Action, string Outcome, JsonElement Data)>> AuditAsync(OidcTestHost host, string action) =>
        await WithScopeAsync(host, async sp =>
        {
            var entries = await sp.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().Where(e => e.Action == action).ToListAsync();
            return entries.Select(e =>
            {
                var root = JsonDocument.Parse(e.DetailsJson).RootElement.Clone();
                return (e.Action, root.GetProperty("outcome").GetString()!, root.GetProperty("data"));
            }).ToList();
        });

    private static async Task AssertOwnedBy(World w, Guid owner, params Guid[] spaces)
    {
        foreach (var id in spaces)
            Assert.Equal(owner, (await GetSpace(w.Host, id))!.OwnerUserId.Value);
    }

    // Escenario: reasignar
    [Fact]
    public async Task Reassigning_gives_both_Spaces_to_pablo_turns_the_personal_one_shared_and_audits_it()
    {
        var w = await SeedAsync();
        await using var _ = w.Host;
        Assert.Equal(HttpStatusCode.NoContent, (await Deactivate(w)).StatusCode);

        var response = await Reassign(w, w.Root, w.Lucia, w.Pablo);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var ids = (await JsonAsync(response)).GetProperty("reassignedSpaceIds").EnumerateArray().Select(e => e.GetGuid()).Order().ToList();
        Assert.Equal(new[] { w.PersonalId, w.Trips }.Order(), ids);
        await AssertOwnedBy(w, w.Pablo, w.PersonalId, w.Trips);
        var personal = (await GetSpace(w.Host, w.PersonalId))!;
        Assert.Equal(SpaceKind.Shared, personal.Kind);
        Assert.Equal("lucia", personal.Name.Value);
        Assert.Null(personal.OwnerInactiveSince);
        Assert.Null((await GetSpace(w.Host, w.Trips))!.OwnerInactiveSince);
        Assert.Null(await WithScopeAsync(w.Host, sp => sp.GetRequiredService<ISpaceRepository>().FindPersonalAsync(new UserId(w.Lucia), default)));
        var audit = Assert.Single(await AuditAsync(w.Host, "storage.user.spaces_reassigned"));
        Assert.Equal("Succeeded", audit.Outcome);
        Assert.Equal("2", audit.Data.GetProperty("count").GetString());
        Assert.Contains(w.Trips.ToString(), audit.Data.GetProperty("spaces").GetString());
        Assert.Contains(w.PersonalId.ToString(), audit.Data.GetProperty("spaces").GetString());
        Assert.Empty((await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, "/api/spaces?ownerInactive=true", null, w.Root))).EnumerateArray());
    }

    // Escenario: la autoría se conserva
    [Fact]
    public async Task The_author_of_a_Version_is_kept_and_no_usage_moves()
    {
        var w = await SeedAsync();
        await using var _ = w.Host;
        var content = new byte[4096];
        new Random(7).NextBytes(content);
        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        var node = await WithScopeAsync(w.Host, async sp =>
        {
            var ingestion = sp.GetRequiredService<IStorageIngestion>();
            await ingestion.StoreBlobAsync(hash, new MemoryStream(content), content.Length, default);
            var result = await ingestion.CommitVersionAsync(AsUser(w.Lucia), new CommitVersionRequest(w.TripsRoot, "foto.jpg", hash, content.Length, DateTimeOffset.UtcNow, null), default);
            return Assert.IsType<CommitVersionResult.Created>(result).NodeId;
        });
        var pabloBearer = await LoginAsync(w.Host, "pablo");
        var pabloBefore = (await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, "/api/me/storage", null, pabloBearer))).GetProperty("usedBytes").GetInt64();
        var spaceBefore = (await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/spaces/{w.Trips}", null, w.Root))).GetProperty("usedBytes").GetInt64();
        Assert.Equal(content.Length, spaceBefore);
        await Deactivate(w);

        Assert.Equal(HttpStatusCode.OK, (await Reassign(w, w.Root, w.Lucia, w.Pablo)).StatusCode);

        var versions = await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/nodes/{node}/versions", null, pabloBearer));
        Assert.Equal(w.Lucia, Assert.Single(versions.EnumerateArray()).GetProperty("uploadedBy").GetProperty("userId").GetGuid());
        var pabloAfter = (await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, "/api/me/storage", null, pabloBearer))).GetProperty("usedBytes").GetInt64();
        Assert.Equal(pabloBefore, pabloAfter);
        var luciaUsed = await WithScopeAsync(w.Host, sp => sp.GetRequiredService<IUsageCounterStore>().GetAsync(UsageScope.ForUser(new UserId(w.Lucia)), default));
        Assert.Equal(content.Length, luciaUsed.UsedBytes);
        var spaceAfter = (await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/spaces/{w.Trips}", null, pabloBearer))).GetProperty("usedBytes").GetInt64();
        Assert.Equal(spaceBefore, spaceAfter);
    }

    // Escenario: usuario no desactivado
    [Fact]
    public async Task An_active_user_is_refused_with_409_user_not_deactivated_and_keeps_her_Spaces()
    {
        var w = await SeedAsync();
        await using var _ = w.Host;

        var response = await Reassign(w, w.Root, w.Lucia, w.Pablo);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("user_not_deactivated", await CodeAsync(response));
        await AssertOwnedBy(w, w.Lucia, w.PersonalId, w.Trips);
        Assert.Empty(await AuditAsync(w.Host, "storage.user.spaces_reassigned"));
    }

    // Escenario: destino no activo o igual al origen
    [Fact]
    public async Task A_target_that_is_deactivated_or_the_origin_is_refused_with_409_and_an_unknown_user_with_404()
    {
        var w = await SeedAsync();
        await using var _ = w.Host;
        var marta = (await SeedUserAsync(w.Host, "marta", IdentityRole.User)).Value;
        await Deactivate(w);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Post, $"/api/admin/users/{marta}/deactivate", null, w.Root)).StatusCode);

        var inactive = await Reassign(w, w.Root, w.Lucia, marta);
        var same = await Reassign(w, w.Root, w.Lucia, w.Lucia);
        var unknown = await Reassign(w, w.Root, w.Lucia, Guid.NewGuid());
        var unknownOrigin = await Reassign(w, w.Root, Guid.NewGuid(), w.Pablo);
        var empty = await SendAsync(w.Host, HttpMethod.Post, $"/api/admin/users/{w.Lucia}/spaces/reassign", new { }, w.Root);

        Assert.Equal((HttpStatusCode.Conflict, "target_not_active"), (inactive.StatusCode, await CodeAsync(inactive)));
        Assert.Equal((HttpStatusCode.Conflict, "same_user"), (same.StatusCode, await CodeAsync(same)));
        Assert.Equal((HttpStatusCode.NotFound, "user_not_found"), (unknown.StatusCode, await CodeAsync(unknown)));
        Assert.Equal((HttpStatusCode.NotFound, "user_not_found"), (unknownOrigin.StatusCode, await CodeAsync(unknownOrigin)));
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        await AssertOwnedBy(w, w.Lucia, w.PersonalId, w.Trips);
    }

    // Escenario: permiso denegado
    [Fact]
    public async Task An_admin_cannot_reassign_the_Spaces_of_an_admin_and_a_plain_user_cannot_reassign_any()
    {
        var w = await SeedAsync();
        await using var _ = w.Host;
        await SeedUserAsync(w.Host, "ana", IdentityRole.Admin);
        var otto = (await SeedUserAsync(w.Host, "otto", IdentityRole.Admin)).Value;
        var ottoSpace = await JsonAsync(await SendAsync(w.Host, HttpMethod.Post, "/api/spaces", new { name = "Otto", ownerUserId = otto }, w.Root));
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Post, $"/api/admin/users/{otto}/deactivate", null, w.Root)).StatusCode);
        var ana = await LoginAsync(w.Host, "ana");

        var denied = await Reassign(w, ana, otto, w.Pablo);
        var byUser = await Reassign(w, await LoginAsync(w.Host, "pablo"), w.Lucia, w.Pablo);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("user_not_manageable", await CodeAsync(denied));
        Assert.Equal(HttpStatusCode.Forbidden, byUser.StatusCode);
        Assert.Equal("user_not_manageable", await CodeAsync(byUser));
        Assert.Equal(2, (await AuditAsync(w.Host, "storage.access.denied")).Count(a => a.Data.GetProperty("operation").GetString() == "reassign"));
        Assert.Equal(otto, (await GetSpace(w.Host, ottoSpace.GetProperty("id").GetGuid()))!.OwnerUserId.Value);
        await AssertOwnedBy(w, w.Lucia, w.PersonalId, w.Trips);
    }

    // Escenario: la reconciliación no deshace la reasignación
    [Fact]
    public async Task The_reconciliation_does_not_undo_the_reassignment_and_a_reactivation_gets_a_new_personal_Space()
    {
        var w = await SeedAsync();
        await using var _ = w.Host;
        await Deactivate(w);
        await Reassign(w, w.Root, w.Lucia, w.Pablo);

        await WithScopeAsync(w.Host, async sp =>
        {
            await sp.GetRequiredService<PersonalSpaces>().ReconcileAsync(default);
            await sp.GetRequiredService<OwnerInactivity>().ReconcileAsync(default);
            return 0;
        });

        Assert.Empty(await WithScopeAsync(w.Host, sp => sp.GetRequiredService<ISpaceRepository>().ListAsync(new SpaceQuery(Owner: new UserId(w.Lucia)), default)));
        await AssertOwnedBy(w, w.Pablo, w.PersonalId, w.Trips);

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Post, $"/api/admin/users/{w.Lucia}/reactivate", null, w.Root)).StatusCode);

        var fresh = await WithScopeAsync(w.Host, sp => sp.GetRequiredService<ISpaceRepository>().FindPersonalAsync(new UserId(w.Lucia), default));
        Assert.NotNull(fresh);
        Assert.NotEqual(w.PersonalId, fresh.Id.Value);
        Assert.Equal("lucia-personal", fresh.Name.Value); // "lucia" still names the Space that is now shared
        await AssertOwnedBy(w, w.Pablo, w.PersonalId, w.Trips);
    }

    // Concurrencia determinista: otra conexión retiene el bloqueo del Espacio personal; las dos reasignaciones esperan y se liberan juntas.
    [Fact]
    public async Task Two_reassignments_blocked_on_the_same_Space_are_serialized_one_moves_everything_and_the_other_finds_nothing()
    {
        var w = await SeedAsync();
        await using var _ = w.Host;
        var marta = (await SeedUserAsync(w.Host, "marta", IdentityRole.User)).Value;
        await Deactivate(w);

        await using var holder = new Npgsql.NpgsqlConnection(w.ConnectionString);
        await holder.OpenAsync();
        var tx = await holder.BeginTransactionAsync();
        await using (var lockRow = new Npgsql.NpgsqlCommand("SELECT \"Id\" FROM storage.spaces WHERE \"Id\" = @id FOR UPDATE", holder, tx))
        {
            lockRow.Parameters.AddWithValue("id", w.PersonalId);
            await lockRow.ExecuteScalarAsync();
        }
        var toPablo = Reassign(w, w.Root, w.Lucia, w.Pablo);
        var toMarta = Reassign(w, w.Root, w.Lucia, marta);
        await WaitUntilBlockedAsync(w.ConnectionString, 2);
        Assert.False(toPablo.IsCompleted || toMarta.IsCompleted);
        await tx.CommitAsync();
        var responses = await Task.WhenAll(toPablo, toMarta);

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var bodies = new List<List<Guid>>();
        foreach (var r in responses)
            bodies.Add((await JsonAsync(r)).GetProperty("reassignedSpaceIds").EnumerateArray().Select(e => e.GetGuid()).Order().ToList());
        Assert.Single(bodies, ids => ids.Count == 2);
        Assert.Single(bodies, ids => ids.Count == 0);
        var winner = bodies.FindIndex(ids => ids.Count == 2);
        Assert.Equal(new[] { w.PersonalId, w.Trips }.Order(), bodies[winner]);
        var target = winner == 0 ? w.Pablo : marta;
        await AssertOwnedBy(w, target, w.PersonalId, w.Trips);
        var audits = await AuditAsync(w.Host, "storage.user.spaces_reassigned");
        Assert.Equal(2, audits.Count);
        var moved = Assert.Single(audits, a => a.Data.GetProperty("count").GetString() == "2");
        Assert.Equal(target.ToString(), moved.Data.GetProperty("to").GetString());
        Assert.Single(audits, a => a.Data.GetProperty("count").GetString() == "0"); // the loser audits that it found nothing
    }

    private static async Task WaitUntilBlockedAsync(string connectionString, int expected)
    {
        await using var monitor = new Npgsql.NpgsqlConnection(connectionString);
        await monitor.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND pid <> pg_backend_pid()", monitor);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            if ((long)(await command.ExecuteScalarAsync())! >= expected)
                return;
            await Task.Delay(50);
        }
        Assert.Fail($"Fewer than {expected} sessions waited for a lock.");
    }

    /// <summary>Reactivates "lucia" right after the reassignment checked her status, the way a request that crosses would.</summary>
    private sealed class ReactivatingIdentityQueries(IIdentityQueries inner, ReactivationHook hook) : IIdentityQueries
    {
        public Task<string?> GetAiCredentialLabelAsync(AiCredentialRef credential, CancellationToken ct) =>
            inner.GetAiCredentialLabelAsync(credential, ct);

        public Task<CurrentPrincipal?> GetAiCredentialPrincipalAsync(AiCredentialRef credential, CancellationToken ct) => inner.GetAiCredentialPrincipalAsync(credential, ct);
        public async Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct)
        {
            var summary = await inner.GetUserSummaryAsync(userId, ct);
            if (userId == hook.User && hook.Take())
                await hook.Run!();
            return summary;
        }

        public Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct) => inner.IsUserActiveAsync(userId, ct);
        public Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> GetDeviceOwnerAsync(Guid deviceId, CancellationToken ct) => inner.GetDeviceOwnerAsync(deviceId, ct);
        public Task<IdentityDeviceSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct) => inner.GetDeviceSummaryAsync(deviceId, ct);
        public Task<IReadOnlyList<IdentityUserSummary>> ListUsersAsync(IdentityUserFilter filter, CancellationToken ct) => inner.ListUsersAsync(filter, ct);
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListActiveDevicesAsync(int skip, int take, CancellationToken ct) => inner.ListActiveDevicesAsync(skip, take, ct);
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListAllDevicesAsync(int skip, int take, CancellationToken ct) => inner.ListAllDevicesAsync(skip, take, ct);
    }

    private sealed class ReactivationHook
    {
        private int _armed;
        public Guid User { get; set; }
        public Func<Task>? Run { get; set; }
        public void Arm() => Interlocked.Exchange(ref _armed, 1);
        public bool Take() => Interlocked.CompareExchange(ref _armed, 0, 1) == 1;
    }

    // Reactivación cruzada: ocurre tras la comprobación de estado y antes de la transacción; la relectura dentro de ella lo detecta.
    [Fact]
    public async Task A_reactivation_that_lands_after_the_status_check_makes_the_reassignment_answer_409_and_moves_nothing()
    {
        var hook = new ReactivationHook();
        var w = await SeedAsync(services =>
        {
            var descriptor = services.Single(d => d.ServiceType == typeof(IIdentityQueries));
            services.Remove(descriptor);
            services.AddScoped<IIdentityQueries>(sp => new ReactivatingIdentityQueries(
                (IIdentityQueries)ActivatorUtilities.CreateInstance(sp, descriptor.ImplementationType!), hook));
        });
        await using var _ = w.Host;
        await Deactivate(w);
        hook.User = w.Lucia;
        hook.Run = async () => Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Post, $"/api/admin/users/{w.Lucia}/reactivate", null, w.Root)).StatusCode);
        hook.Arm();

        var response = await Reassign(w, w.Root, w.Lucia, w.Pablo);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("user_not_deactivated", await CodeAsync(response));
        await AssertOwnedBy(w, w.Lucia, w.PersonalId, w.Trips);
        Assert.Equal(SpaceKind.Personal, (await GetSpace(w.Host, w.PersonalId))!.Kind);
        Assert.Empty(await AuditAsync(w.Host, "storage.user.spaces_reassigned"));
    }
}
