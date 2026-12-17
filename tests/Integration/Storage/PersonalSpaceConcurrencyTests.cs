using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Domain;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0051, concurrency of the personal Space (storage.md 6.4) against PostgreSQL: two writers that race for the same user or the
/// same name. A rolled back unit of work must leave nothing behind in the scoped context, or the next attempt re-inserts a phantom row.
/// </summary>
public sealed class PersonalSpaceConcurrencyTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    /// <summary>Wraps the real repository and runs a hook right after <see cref="NameExistsAsync"/> answered (the check-then-insert window).</summary>
    private sealed class RacingSpaceRepository(ISpaceRepository inner, Func<string, Task> afterNameCheck) : ISpaceRepository
    {
        public Task<Space?> GetAsync(SpaceId id, CancellationToken ct) => inner.GetAsync(id, ct);
        public Task<Space?> GetForUpdateAsync(SpaceId id, CancellationToken ct) => inner.GetForUpdateAsync(id, ct);
        public Task<SpaceState?> LockStateSharedAsync(SpaceId id, CancellationToken ct) => inner.LockStateSharedAsync(id, ct);
        public Task<Space?> FindPersonalAsync(UserId owner, CancellationToken ct) => inner.FindPersonalAsync(owner, ct);

        public async Task<bool> NameExistsAsync(string normalizedName, CancellationToken ct)
        {
            var exists = await inner.NameExistsAsync(normalizedName, ct);
            await afterNameCheck(normalizedName);
            return exists;
        }

        public Task<IReadOnlyList<Space>> ListAsync(SpaceQuery query, CancellationToken ct) => inner.ListAsync(query, ct);
        public Task AddAsync(Space space, Node root, CancellationToken ct) => inner.AddAsync(space, root, ct);
        public Task UpdateAsync(Space space, CancellationToken ct) => inner.UpdateAsync(space, ct);
        public Task RemoveAsync(SpaceId id, CancellationToken ct) => inner.RemoveAsync(id, ct);
    }

    private async Task<OidcTestHost> StartAsync()
    {
        var database = $"personal_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
    }

    private static PersonalSpaces Racing(IServiceProvider sp, Func<string, Task> afterNameCheck) =>
        ActivatorUtilities.CreateInstance<PersonalSpaces>(sp, (ISpaceRepository)new RacingSpaceRepository(sp.GetRequiredService<ISpaceRepository>(), afterNameCheck));

    private static async Task<T> InScopeAsync<T>(OidcTestHost host, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private static Task<IReadOnlyList<Space>> AllAsync(OidcTestHost host) =>
        InScopeAsync(host, sp => sp.GetRequiredService<ISpaceRepository>().ListAsync(new SpaceQuery(), default));

    private static Task<Space?> EnsureCompetitorAsync(OidcTestHost host, Guid user) =>
        InScopeAsync(host, sp => sp.GetRequiredService<PersonalSpaces>().EnsureAsync(user, default));

    [Fact]
    public async Task Two_concurrent_EnsureAsync_of_the_same_user_leave_a_single_personal_Space_and_no_exception()
    {
        await using var host = await StartAsync();
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        using var barrier = new Barrier(2);
        Task<Space?> One() => InScopeAsync(host, sp => Racing(sp, _ =>
        {
            barrier.SignalAndWait(TimeSpan.FromSeconds(20)); // both checked the name before either inserts
            return Task.CompletedTask;
        }).EnsureAsync(lucia, default)).WaitAsync(TimeSpan.FromSeconds(30));

        var results = await Task.WhenAll(Task.Run(One), Task.Run(One));

        Assert.All(results, r => Assert.NotNull(r));
        Assert.Equal(results[0]!.Id, results[1]!.Id);
        var space = Assert.Single(await AllAsync(host));
        Assert.Equal(SpaceKind.Personal, space.Kind);
        Assert.Equal("lucia", space.Name.Value);
    }

    [Fact]
    public async Task A_name_taken_by_another_transaction_after_the_check_ends_in_lucia_personal()
    {
        await using var host = await StartAsync();
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        var pablo = (await SeedUserAsync(host, "pablo", IdentityRole.User)).Value;
        var taken = false;

        var space = await InScopeAsync(host, sp => Racing(sp, async name =>
        {
            if (taken || !string.Equals(name, "lucia", StringComparison.OrdinalIgnoreCase)) return;
            taken = true;
            await InScopeAsync(host, async other =>
            {
                var now = DateTimeOffset.UtcNow;
                var (shared, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("lucia"), SpaceKind.Shared, new UserId(pablo), null, null, 30, now,
                    other.GetRequiredService<IStorageSettings>().Current.DefaultVersioning.ToPolicy());
                await other.GetRequiredService<ISpaceRepository>().AddAsync(shared, root, default);
                return 0;
            });
        }).EnsureAsync(lucia, default)).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(taken, "hook did not fire"); Assert.Equal("lucia-personal", space!.Name.Value, ignoreCase: false);
        var all = await AllAsync(host);
        Assert.Equal(["lucia", "lucia-personal"], all.Select(s => s.Name.Value).Order().ToArray());
    }

    [Fact]
    public async Task A_reconciliation_that_loses_a_race_for_one_user_still_creates_the_others()
    {
        await using var host = await StartAsync();
        var users = new Dictionary<string, Guid>
        {
            ["lucia"] = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value,
            ["pablo"] = (await SeedUserAsync(host, "pablo", IdentityRole.User)).Value,
            ["marta"] = (await SeedUserAsync(host, "marta", IdentityRole.User)).Value,
        };
        var raced = false;

        var created = await InScopeAsync(host, sp => Racing(sp, async name =>
        {
            if (raced || !users.TryGetValue(name.ToLowerInvariant(), out var user)) return;
            raced = true;
            await EnsureCompetitorAsync(host, user); // another writer creates this user's Space first
        }).ReconcileAsync(default)).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(2, created); // the one that another writer won is not counted
        var all = await AllAsync(host);
        Assert.Equal(3, all.Count(s => s.Kind == SpaceKind.Personal));
        Assert.Equal(users.Values.Order(), all.Select(s => s.OwnerUserId.Value).Order());
    }
}
