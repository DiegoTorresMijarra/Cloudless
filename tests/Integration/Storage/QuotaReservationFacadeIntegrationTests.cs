using System.Security.Cryptography;
using DeviceCloud.Adapters.BlobStore.FileSystem;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>Issue 0101 on PostgreSQL (ADR-0017, integration layer): reserving, releasing and consuming a reservation on commit, with races.</summary>
public sealed class QuotaReservationFacadeIntegrationTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    private sealed class AllowAll : IAuthorizationService
    {
        public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct) =>
            Task.FromResult<AuthorizationDecision>(new AuthorizationDecision.Allowed(false));
    }

    private sealed class NoIdentity : IIdentityQueries
    {
        public Task<string?> GetAiCredentialLabelAsync(AiCredentialRef credential, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<CurrentPrincipal?> GetAiCredentialPrincipalAsync(AiCredentialRef credential, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct) => Task.FromResult<IdentityUserSummary?>(null);
        public Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> GetDeviceOwnerAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityDeviceSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityUserSummary>> ListUsersAsync(IdentityUserFilter filter, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListActiveDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListAllDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class NullAudit : IAuditLog
    {
        public Task RecordAsync(AuditRecord record, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class NullEvents : IStorageEventPublisher
    {
        public Task PublishAsync(IStorageEvent @event, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Rig(StorageTestDatabase db, string root) : IAsyncDisposable
    {
        public StorageTestDatabase Db { get; } = db;

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static readonly Guid Lucia = Guid.NewGuid();
    private static readonly Guid Phone = Guid.NewGuid();
    private static readonly DateTimeOffset T10 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private async Task<Rig> NewRigAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "reserve-" + Guid.NewGuid().ToString("N"));
        var db = await fixture.CreateAsync(services =>
        {
            QueriesOverService.Register(services);
            services.AddSingleton<IAuthorizationService>(new AllowAll());
            services.AddSingleton<IAdministrationScope>(new AllowAllAdministrationScope());
            services.AddSingleton<IIdentityQueries>(new NoIdentity());
            services.AddSingleton<IAuditLog>(new NullAudit());
            services.AddSingleton<IStorageEventPublisher>(new NullEvents());
            services.AddSingleton<IBlobStore>(new FileSystemBlobStore(root));
        });
        return new Rig(db, root);
    }

    private static byte[] Content(char c, int size) => System.Text.Encoding.UTF8.GetBytes(new string(c, size));

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static async Task<CommitVersionResult> CommitAsync(Rig rig, Guid parent, string name, byte[] bytes, Guid? reservation = null, long share = 0)
    {
        await using var scope = rig.Db.Scope();
        var ingestion = scope.ServiceProvider.GetRequiredService<IStorageIngestion>();
        await ingestion.StoreBlobAsync(Sha(bytes), new MemoryStream(bytes), bytes.Length, CancellationToken.None);
        var principal = new CurrentPrincipal(DeviceCloud.Identity.Contracts.PrincipalType.Device, Phone, Lucia, DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);
        return await ingestion.CommitVersionAsync(principal, new CommitVersionRequest(parent, name, Sha(bytes), bytes.Length, T10, Phone, reservation, share), CancellationToken.None);
    }

    private static Task<int> ExecAsync(Rig rig, string sql) =>
        rig.Db.ScalarAsync<int>($"WITH u AS ({sql} RETURNING 1) SELECT count(*)::int FROM u");

    private static Task<long> CounterAsync(Rig rig, string column, string type, Guid id) =>
        rig.Db.ScalarAsync<long>($"SELECT coalesce(max(\"{column}\"), 0)::bigint FROM storage.usage_counters WHERE \"ScopeType\" = '{type}' AND \"ScopeId\" = '{id}'");

    private async Task<(Rig Rig, TreeDriver Tree)> QuotaSpaceAsync(long quota)
    {
        var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        await ExecAsync(rig, $"UPDATE storage.spaces SET \"QuotaBytes\" = {quota} WHERE \"Id\" = '{tree.Space.Id.Value}'");
        return (rig, tree);
    }

    private static async Task<QuotaReservationResult> ReserveAsync(Rig rig, TreeDriver tree, Guid holder, long bytes)
    {
        await using var scope = rig.Db.Scope();
        return await scope.ServiceProvider.GetRequiredService<IStorageIngestion>().ReserveQuotaAsync(
            new QuotaReservationRequest("BackupRun", holder, tree.Space.Id.Value, Lucia, bytes, T10.AddDays(1)), CancellationToken.None);
    }

    private static async Task<long> ReleaseAsync(Rig rig, Guid holder, string reason = "Completed")
    {
        await using var scope = rig.Db.Scope();
        return await scope.ServiceProvider.GetRequiredService<IStorageIngestion>().ReleaseQuotaReservationAsync("BackupRun", holder, reason, CancellationToken.None);
    }

    // Escenario: reservar cabe, es idempotente por titular y suma a lo reservado del Espacio
    [Fact]
    public async Task Reserving_adds_to_the_reserved_bytes_and_is_idempotent_by_holder()
    {
        var (rig, tree) = await QuotaSpaceAsync(100);
        await using var _ = rig;
        var holder = Guid.NewGuid();

        var first = Assert.IsType<QuotaReservationResult.Reserved>(await ReserveAsync(rig, tree, holder, 60));
        var again = Assert.IsType<QuotaReservationResult.Reserved>(await ReserveAsync(rig, tree, holder, 60));

        Assert.Equal(first.ReservationId, again.ReservationId);
        Assert.Equal(60, await CounterAsync(rig, "ReservedBytes", "Space", tree.Space.Id.Value));
        Assert.Equal(1, await rig.Db.ScalarAsync<int>($"SELECT count(*)::int FROM storage.quota_reservations WHERE \"HolderId\" = '{holder}'"));
    }

    // Escenario: no cabe, devuelve las faltas y no toca contadores
    [Fact]
    public async Task Reserving_beyond_the_quota_lists_the_shortfall_and_changes_nothing()
    {
        var (rig, tree) = await QuotaSpaceAsync(100);
        await using var _ = rig;
        Assert.IsType<QuotaReservationResult.Reserved>(await ReserveAsync(rig, tree, Guid.NewGuid(), 60));

        var result = Assert.IsType<QuotaReservationResult.Insufficient>(await ReserveAsync(rig, tree, Guid.NewGuid(), 50));

        var shortfall = Assert.Single(result.Shortfalls);
        Assert.Equal(("space", 50L, 40L, 10L), (shortfall.Scope, shortfall.RequiredBytes, shortfall.AvailableBytes, shortfall.MissingBytes));
        Assert.Equal(60, await CounterAsync(rig, "ReservedBytes", "Space", tree.Space.Id.Value));
    }

    // Escenario: el Espacio se está eliminando
    [Fact]
    public async Task Reserving_in_a_Space_being_deleted_is_refused()
    {
        var (rig, tree) = await QuotaSpaceAsync(100);
        await using var _ = rig;
        await ExecAsync(rig, $"UPDATE storage.spaces SET \"State\" = 'Deleting' WHERE \"Id\" = '{tree.Space.Id.Value}'");

        Assert.IsType<QuotaReservationResult.SpaceDeleting>(await ReserveAsync(rig, tree, Guid.NewGuid(), 10));
    }

    // Escenario: titular ya liberado (R8)
    [Fact]
    public async Task A_released_holder_gets_Released_and_no_new_reservation()
    {
        var (rig, tree) = await QuotaSpaceAsync(100);
        await using var _ = rig;
        var holder = Guid.NewGuid();
        Assert.IsType<QuotaReservationResult.Reserved>(await ReserveAsync(rig, tree, holder, 30));
        Assert.Equal(30, await ReleaseAsync(rig, holder));
        Assert.Equal(0, await ReleaseAsync(rig, holder));

        Assert.IsType<QuotaReservationResult.Released>(await ReserveAsync(rig, tree, holder, 30));
        Assert.Equal(0, await CounterAsync(rig, "ReservedBytes", "Space", tree.Space.Id.Value));
        Assert.Equal(1, await rig.Db.ScalarAsync<int>($"SELECT count(*)::int FROM storage.quota_reservations WHERE \"HolderId\" = '{holder}'"));
    }

    // Escenario: consumir al confirmar la Versión conserva usado + reservado
    [Fact]
    public async Task Committing_with_a_reservation_moves_bytes_from_reserved_to_used()
    {
        var (rig, tree) = await QuotaSpaceAsync(100);
        await using var _ = rig;
        var holder = Guid.NewGuid();
        var reserved = Assert.IsType<QuotaReservationResult.Reserved>(await ReserveAsync(rig, tree, holder, 60));

        var result = await CommitAsync(rig, tree.Root.Id.Value, "a.bin", Content('a', 10), reserved.ReservationId, 10);

        Assert.IsType<CommitVersionResult.Created>(result);
        Assert.Equal(10, await CounterAsync(rig, "UsedBytes", "Space", tree.Space.Id.Value));
        Assert.Equal(50, await CounterAsync(rig, "ReservedBytes", "Space", tree.Space.Id.Value));
        Assert.Equal(50, await rig.Db.ScalarAsync<long>($"SELECT \"RemainingBytes\" FROM storage.quota_reservations WHERE \"Id\" = '{reserved.ReservationId}'"));
        Assert.Equal(50, await ReleaseAsync(rig, holder));
        Assert.Equal(0, await CounterAsync(rig, "ReservedBytes", "Space", tree.Space.Id.Value));
    }

    // Escenario: tras liberar, ya no hay hueco reservado y la cuota rechaza
    [Fact]
    public async Task After_releasing_the_reservation_a_commit_beyond_the_quota_is_rejected()
    {
        var (rig, tree) = await QuotaSpaceAsync(100);
        await using var _ = rig;
        var holder = Guid.NewGuid();
        var reserved = Assert.IsType<QuotaReservationResult.Reserved>(await ReserveAsync(rig, tree, holder, 60));
        await ExecAsync(rig, "INSERT INTO storage.usage_counters (\"ScopeType\", \"ScopeId\", \"UsedBytes\", \"ReservedBytes\") " +
            $"VALUES ('Space', '{tree.Space.Id.Value}', 30, 0) ON CONFLICT (\"ScopeType\", \"ScopeId\") DO UPDATE SET \"UsedBytes\" = 30");
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, tree.Root.Id.Value, "ok.bin", Content('b', 10), reserved.ReservationId, 10));
        await ReleaseAsync(rig, holder);

        var result = await CommitAsync(rig, tree.Root.Id.Value, "late.bin", Content('c', 70), reserved.ReservationId, 70);

        Assert.Equal("space", Assert.IsType<CommitVersionResult.QuotaExceeded>(result).Scope);
    }

    // Escenario: Q80, con la cuota bajada el exceso es cero y el commit pasa
    [Fact]
    public async Task With_the_quota_lowered_a_commit_covered_by_the_reservation_still_passes()
    {
        var (rig, tree) = await QuotaSpaceAsync(100);
        await using var _ = rig;
        var holder = Guid.NewGuid();
        var reserved = Assert.IsType<QuotaReservationResult.Reserved>(await ReserveAsync(rig, tree, holder, 40));
        await ExecAsync(rig, $"UPDATE storage.spaces SET \"QuotaBytes\" = 20 WHERE \"Id\" = '{tree.Space.Id.Value}'");

        var result = await CommitAsync(rig, tree.Root.Id.Value, "q.bin", Content('d', 30), reserved.ReservationId, 30);

        Assert.IsType<CommitVersionResult.Created>(result);
        Assert.Equal(30, await CounterAsync(rig, "UsedBytes", "Space", tree.Space.Id.Value));
        Assert.Equal(10, await CounterAsync(rig, "ReservedBytes", "Space", tree.Space.Id.Value));
    }

    // Escenario: carreras. Una reserva de 60 contra 10 commits de 10 con cuota 100: nunca usado + reservado > cuota.
    [Fact]
    public async Task A_reservation_racing_commits_never_exceeds_the_quota()
    {
        var (rig, tree) = await QuotaSpaceAsync(100);
        await using var _ = rig;
        var holder = Guid.NewGuid();
        var tasks = new List<Task<CommitVersionResult>>();
        for (var i = 0; i < 10; i++)
        {
            var name = $"f{i}.bin";
            var bytes = Content((char)('a' + i), 10);
            tasks.Add(Task.Run(() => CommitAsync(rig, tree.Root.Id.Value, name, bytes)));
        }
        var reserve = Task.Run(() => ReserveAsync(rig, tree, holder, 60));
        var results = await Task.WhenAll(tasks);
        var reservation = await reserve;

        var used = await CounterAsync(rig, "UsedBytes", "Space", tree.Space.Id.Value);
        var reservedBytes = await CounterAsync(rig, "ReservedBytes", "Space", tree.Space.Id.Value);
        Assert.True(used + reservedBytes <= 100, $"used {used} + reserved {reservedBytes}");
        Assert.Equal(10L * results.Count(r => r is CommitVersionResult.Created), used);
        Assert.Equal(reservation is QuotaReservationResult.Reserved ? 60 : 0, reservedBytes);
        if (reservation is QuotaReservationResult.Reserved) Assert.True(used <= 40, $"used {used} with 60 reserved");
    }

    // Escenario: liberar y confirmar a la vez no descuenta dos veces ni se interbloquea (orden §6.4: contadores, luego reserva)
    [Fact]
    public async Task Releasing_while_committing_does_not_discount_twice_nor_deadlock()
    {
        var (rig, tree) = await QuotaSpaceAsync(1000);
        await using var _ = rig;
        var holder = Guid.NewGuid();
        var reserved = Assert.IsType<QuotaReservationResult.Reserved>(await ReserveAsync(rig, tree, holder, 500));
        var tasks = Enumerable.Range(0, 8).Select(i =>
            Task.Run(() => CommitAsync(rig, tree.Root.Id.Value, $"r{i}.bin", Content((char)('a' + i), 10), reserved.ReservationId, 10))).ToList();
        var release = Task.Run(() => ReleaseAsync(rig, holder));

        var results = await Task.WhenAll(tasks);
        var released = await release;

        Assert.All(results, r => Assert.IsType<CommitVersionResult.Created>(r));
        var used = await CounterAsync(rig, "UsedBytes", "Space", tree.Space.Id.Value);
        Assert.Equal(80, used);
        Assert.Equal(0, await CounterAsync(rig, "ReservedBytes", "Space", tree.Space.Id.Value));
        Assert.InRange(released, 420, 500); // what the commits that came before the release consumed is not released twice
        Assert.Equal(0, (500 - released) % 10);
    }
}
