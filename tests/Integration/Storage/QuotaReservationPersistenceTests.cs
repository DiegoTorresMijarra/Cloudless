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

/// <summary>Issue 0100 on PostgreSQL (ADR-0017, integration layer): the reservation table, its unique holder and the admission that counts what is reserved.</summary>
public sealed class QuotaReservationPersistenceTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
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

    private static async Task<CommitVersionResult> CommitAsync(Rig rig, Guid parent, string name, byte[] bytes)
    {
        await using var scope = rig.Db.Scope();
        var ingestion = scope.ServiceProvider.GetRequiredService<IStorageIngestion>();
        await ingestion.StoreBlobAsync(Sha(bytes), new MemoryStream(bytes), bytes.Length, CancellationToken.None);
        var principal = new CurrentPrincipal(DeviceCloud.Identity.Contracts.PrincipalType.Device, Phone, Lucia, DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);
        return await ingestion.CommitVersionAsync(principal, new CommitVersionRequest(parent, name, Sha(bytes), bytes.Length, T10, Phone), CancellationToken.None);
    }

    private static Task<int> ExecAsync(Rig rig, string sql) =>
        rig.Db.ScalarAsync<int>($"WITH u AS ({sql} RETURNING 1) SELECT count(*)::int FROM u");

    private static Task<long> CounterAsync(Rig rig, string column, string type, Guid id) =>
        rig.Db.ScalarAsync<long>($"SELECT coalesce(max(\"{column}\"), 0)::bigint FROM storage.usage_counters WHERE \"ScopeType\" = '{type}' AND \"ScopeId\" = '{id}'");

    private static async Task ReserveAsync(Rig rig, TreeDriver tree, long bytes)
    {
        await ExecAsync(rig, $"UPDATE storage.spaces SET \"QuotaBytes\" = 100 WHERE \"Id\" = '{tree.Space.Id.Value}'");
        await ExecAsync(rig, "INSERT INTO storage.usage_counters (\"ScopeType\", \"ScopeId\", \"UsedBytes\", \"ReservedBytes\") " +
            $"VALUES ('Space', '{tree.Space.Id.Value}', 60, {bytes})");
        await ExecAsync(rig,
            "INSERT INTO storage.quota_reservations (\"Id\", \"HolderKind\", \"HolderId\", \"SpaceId\", \"UserId\", \"ReservedBytes\", \"RemainingBytes\", \"State\", \"CreatedAt\", \"ExpiresAt\") " +
            $"VALUES (gen_random_uuid(), 'BackupRun', gen_random_uuid(), '{tree.Space.Id.Value}', '{Lucia}', {bytes}, {bytes}, 'Active', now(), now() + interval '1 day')");
    }

    // Escenario: lo reservado cuenta en la admisión (60 de 100 usados y 30 reservados)
    [Fact]
    public async Task What_is_reserved_counts_in_the_admission()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        await ReserveAsync(rig, tree, 30);

        var result = await CommitAsync(rig, tree.Root.Id.Value, "big.bin", Content('a', 15));

        Assert.Equal("space", Assert.IsType<CommitVersionResult.QuotaExceeded>(result).Scope);
        Assert.Equal(60, await CounterAsync(rig, "UsedBytes", "Space", tree.Space.Id.Value));
        Assert.Equal(30, await CounterAsync(rig, "ReservedBytes", "Space", tree.Space.Id.Value));
        Assert.Equal(0, await rig.Db.ScalarAsync<int>("SELECT count(*)::int FROM storage.file_versions"));
    }

    // Escenario: cabe con lo reservado
    [Fact]
    public async Task A_Version_that_fits_beside_what_is_reserved_is_created()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        await ReserveAsync(rig, tree, 30);

        var result = await CommitAsync(rig, tree.Root.Id.Value, "ok.bin", Content('a', 10));

        Assert.IsType<CommitVersionResult.Created>(result);
        Assert.Equal(70, await CounterAsync(rig, "UsedBytes", "Space", tree.Space.Id.Value));
        Assert.Equal(30, await CounterAsync(rig, "ReservedBytes", "Space", tree.Space.Id.Value));
    }

    // Escenario: concurrentes en el límite, entran las que caben con lo reservado y ninguna lo supera
    [Fact]
    public async Task Concurrent_commits_at_the_limit_never_exceed_used_plus_reserved()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        await ReserveAsync(rig, tree, 30); // 60 used + 30 reserved of 100: room for 10

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(i =>
            Task.Run(() => CommitAsync(rig, tree.Root.Id.Value, $"x{i}.bin", Content((char)('a' + i), 5)))).ToArray()).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(2, results.Count(r => r is CommitVersionResult.Created));
        Assert.Equal(4, results.Count(r => r is CommitVersionResult.QuotaExceeded));
        Assert.Equal(70, await CounterAsync(rig, "UsedBytes", "Space", tree.Space.Id.Value));
    }

    // Escenario: una sola reserva por titular (índice único)
    [Fact]
    public async Task A_second_reservation_of_the_same_holder_is_rejected_by_the_unique_index()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var holder = Guid.NewGuid();
        string Insert() => "INSERT INTO storage.quota_reservations (\"Id\", \"HolderKind\", \"HolderId\", \"SpaceId\", \"UserId\", \"ReservedBytes\", \"RemainingBytes\", \"State\", \"CreatedAt\", \"ExpiresAt\") " +
            $"VALUES (gen_random_uuid(), 'BackupRun', '{holder}', '{tree.Space.Id.Value}', '{Lucia}', 10, 10, 'Active', now(), now() + interval '1 day')";
        await ExecAsync(rig, Insert());

        var error = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(rig, Insert()));

        Assert.Equal((PostgresErrorCodes.UniqueViolation, "ux_quota_reservations_holder"), (error.SqlState, error.ConstraintName));
    }

    // Escenario: lo reservado nunca es negativo ni el resto supera lo reservado
    [Fact]
    public async Task The_table_rejects_a_remainder_above_what_was_reserved()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();

        var error = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(rig,
            "INSERT INTO storage.quota_reservations (\"Id\", \"HolderKind\", \"HolderId\", \"SpaceId\", \"UserId\", \"ReservedBytes\", \"RemainingBytes\", \"State\", \"CreatedAt\", \"ExpiresAt\") " +
            $"VALUES (gen_random_uuid(), 'BackupRun', gen_random_uuid(), '{tree.Space.Id.Value}', '{Lucia}', 10, 11, 'Active', now(), now())"));

        Assert.Equal("ck_quota_reservations_bytes", error.ConstraintName);
    }

    // Escenario: el repositorio guarda, busca, lista y suma las reservas
    [Fact]
    public async Task The_repository_stores_finds_lists_and_sums_the_reservations()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var holder = new ReservationHolder(ReservationHolderKind.BackupRun, Guid.NewGuid());
        var created = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        var reservation = QuotaReservation.Create(holder, tree.Space.Id, new UserId(Lucia), 40, created, created.AddHours(1));
        await using var scope = rig.Db.Scope();
        var repository = scope.ServiceProvider.GetRequiredService<DeviceCloud.Storage.Application.Ports.IQuotaReservationRepository>();

        await repository.AddAsync(reservation, CancellationToken.None);
        var duplicate = await Record.ExceptionAsync(() => repository.AddAsync(
            QuotaReservation.Create(holder, tree.Space.Id, new UserId(Lucia), 5, created, created.AddHours(1)), CancellationToken.None));

        var found = await repository.FindByHolderAsync(holder, CancellationToken.None);
        var expired = await ToListAsync(repository.ListExpiredAsync(created.AddHours(2), CancellationToken.None));
        var notExpired = await ToListAsync(repository.ListExpiredAsync(created.AddMinutes(30), CancellationToken.None));
        var bySpace = await ToListAsync(repository.ListActiveBySpaceAsync(tree.Space.Id, CancellationToken.None));
        var old = await ToListAsync(repository.ListActiveAsync(ReservationHolderKind.BackupRun, created.AddMinutes(1), CancellationToken.None));
        var sumSpace = await repository.SumActiveAsync(UsageScope.ForSpace(tree.Space.Id), CancellationToken.None);
        reservation.TryConsume(15, out _);
        await repository.UpdateAsync(reservation, CancellationToken.None);
        var sumUser = await repository.SumActiveAsync(UsageScope.ForUser(new UserId(Lucia)), CancellationToken.None);
        reservation.Release(ReservationReleaseReason.Completed, created.AddMinutes(10));
        await repository.UpdateAsync(reservation, CancellationToken.None);
        var after = await repository.GetAsync(reservation.Id, CancellationToken.None);
        var sumAfter = await repository.SumActiveAsync(UsageScope.ForSpace(tree.Space.Id), CancellationToken.None);

        Assert.IsType<StorageUniqueViolationException>(duplicate);
        Assert.Equal((reservation.Id, 40L, ReservationState.Active), (found!.Id, found.RemainingBytes, found.State));
        Assert.Equal(new[] { reservation.Id }, expired.Select(r => r.Id));
        Assert.Empty(notExpired);
        Assert.Equal(new[] { reservation.Id }, bySpace.Select(r => r.Id));
        Assert.Equal(new[] { reservation.Id }, old.Select(r => r.Id));
        Assert.Equal((40L, 25L, 0L), (sumSpace, sumUser, sumAfter));
        Assert.Equal((ReservationState.Released, ReservationReleaseReason.Completed, 0L), (after!.State, after.ReleaseReason, after.RemainingBytes));
    }

    private static async Task<List<T>> ToListAsync<T>(IAsyncEnumerable<T> source)
    {
        var list = new List<T>();
        await foreach (var item in source) list.Add(item);
        return list;
    }
}
