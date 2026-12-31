using System.Security.Cryptography;
using DeviceCloud.Adapters.BlobStore.FileSystem;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Quota;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Storage.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IdentityGlobalRole = DeviceCloud.Identity.Contracts.GlobalRole;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>Issue 0102 on PostgreSQL (ADR-0017, integration layer): expiry of reservations, recount of what is reserved and release on Space deletion, with races.</summary>
public sealed class QuotaReservationExpiryIntegrationTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    private sealed class AllowAll : IAuthorizationService
    {
        public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct) =>
            Task.FromResult<AuthorizationDecision>(new AuthorizationDecision.Allowed(false));
    }

    private sealed class ActiveUsers : IIdentityQueries
    {
        public Task<string?> GetAiCredentialLabelAsync(AiCredentialRef credential, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<CurrentPrincipal?> GetAiCredentialPrincipalAsync(AiCredentialRef credential, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct) =>
            Task.FromResult<IdentityUserSummary?>(new IdentityUserSummary(userId, "user", "User", IdentityGlobalRole.User, IdentityUserStatus.Active, null));

        public Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> GetDeviceOwnerAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityDeviceSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityUserSummary>> ListUsersAsync(IdentityUserFilter filter, CancellationToken ct) => Task.FromResult<IReadOnlyList<IdentityUserSummary>>([]);
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListActiveDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListAllDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class CapturingAudit : IAuditLog
    {
        public List<AuditRecord> Records { get; } = [];

        public Task RecordAsync(AuditRecord record, CancellationToken ct)
        {
            lock (Records)
                Records.Add(record);
            return Task.CompletedTask;
        }
    }

    private sealed class NullEvents : IStorageEventPublisher
    {
        public Task PublishAsync(IStorageEvent @event, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Rig(StorageTestDatabase db, string root, TreeDriver tree, CapturingAudit audit) : IAsyncDisposable
    {
        public StorageTestDatabase Db { get; } = db;
        public TreeDriver Tree { get; } = tree;
        public CapturingAudit Audit { get; } = audit;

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

    private static readonly Guid Phone = Guid.NewGuid();
    private static readonly Guid RootUser = Guid.NewGuid();
    private static readonly DateTimeOffset Mtime = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private async Task<Rig> NewRigAsync(long quota = 100)
    {
        var root = Path.Combine(Path.GetTempPath(), "reserve-expiry-" + Guid.NewGuid().ToString("N"));
        var audit = new CapturingAudit();
        var db = await fixture.CreateAsync(services =>
        {
            QueriesOverService.Register(services);
            services.AddSingleton<IAuthorizationService>(new AllowAll());
            services.AddSingleton<IAdministrationScope>(new AllowAllAdministrationScope());
            services.AddSingleton<IIdentityQueries>(new ActiveUsers());
            services.AddSingleton<IAuditLog>(audit);
            services.AddSingleton<IStorageEventPublisher>(new NullEvents());
            services.AddSingleton<IBlobStore>(new FileSystemBlobStore(root));
        });
        var tree = await new TreeDriver(db).CreateSpaceAsync("Viajes");
        var rig = new Rig(db, root, tree, audit);
        await ExecAsync(rig, $"UPDATE storage.spaces SET \"QuotaBytes\" = {quota} WHERE \"Id\" = '{tree.Space.Id.Value}'");
        return rig;
    }

    private static Task<int> ExecAsync(Rig rig, string sql) =>
        rig.Db.ScalarAsync<int>($"WITH u AS ({sql} RETURNING 1) SELECT count(*)::int FROM u");

    private static Task<long> CounterAsync(Rig rig, string type, Guid id) =>
        rig.Db.ScalarAsync<long>($"SELECT coalesce(max(\"ReservedBytes\"), 0)::bigint FROM storage.usage_counters WHERE \"ScopeType\" = '{type}' AND \"ScopeId\" = '{id}'");

    private static Task<long> UsedAsync(Rig rig, string type, Guid id) =>
        rig.Db.ScalarAsync<long>($"SELECT coalesce(max(\"UsedBytes\"), 0)::bigint FROM storage.usage_counters WHERE \"ScopeType\" = '{type}' AND \"ScopeId\" = '{id}'");

    private static Task<string> ReasonAsync(Rig rig, Guid holder) =>
        rig.Db.ScalarAsync<string>($"SELECT coalesce(\"ReleaseReason\", 'none') FROM storage.quota_reservations WHERE \"HolderId\" = '{holder}'");

    private static Task<long> ActiveCountAsync(Rig rig) =>
        rig.Db.ScalarAsync<long>("SELECT count(*) FROM storage.quota_reservations WHERE \"State\" = 'Active'");

    private static async Task<T> InScopeAsync<T>(Rig rig, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = rig.Db.Scope();
        return await action(scope.ServiceProvider);
    }

    private static Task<QuotaReservationResult> ReserveAsync(Rig rig, Guid holder, long bytes) => InScopeAsync(rig, sp =>
        sp.GetRequiredService<IStorageIngestion>().ReserveQuotaAsync(
            new QuotaReservationRequest("BackupRun", holder, rig.Tree.Space.Id.Value, rig.Tree.Owner.Value, bytes, DateTimeOffset.UtcNow.AddDays(1)), CancellationToken.None));

    private static Task<ExpireQuotaReservationsResult> ExpireAsync(Rig rig) => InScopeAsync(rig, sp => sp.GetRequiredService<ExpireQuotaReservations>().ExecuteAsync(CancellationToken.None));

    private static Task<CommitVersionResult> CommitAsync(Rig rig, string text, Guid? reservation, long share)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        return InScopeAsync(rig, async sp =>
        {
            var ingestion = sp.GetRequiredService<IStorageIngestion>();
            await ingestion.StoreBlobAsync(hash, new MemoryStream(bytes), bytes.Length, CancellationToken.None);
            var principal = new CurrentPrincipal(DeviceCloud.Identity.Contracts.PrincipalType.Device, Phone, rig.Tree.Owner.Value, IdentityGlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);
            return await ingestion.CommitVersionAsync(principal, new CommitVersionRequest(rig.Tree.Root.Id.Value, "a.bin", hash, bytes.Length, Mtime, Phone, reservation, share), CancellationToken.None);
        });
    }

    private static CurrentPrincipal Superadmin => new(DeviceCloud.Identity.Contracts.PrincipalType.User, RootUser, RootUser, IdentityGlobalRole.Superadmin, null, Guid.NewGuid(), SessionKind.Pwa);

    private static Task DeleteSpaceAsync(Rig rig) => InScopeAsync(rig, async sp =>
    {
        await sp.GetRequiredService<SpaceDeletion>().DeleteAsync(Superadmin, rig.Tree.Space.Id.Value, "Viajes", null, CancellationToken.None);
        return 0;
    });

    private static Task<SpaceDeletionResult> ProcessDeletionAsync(Rig rig) => InScopeAsync(rig, sp => sp.GetRequiredService<SpaceDeletion>().ProcessAsync(CancellationToken.None));

    private static async Task WaitForLockWaiterAsync(Rig rig)
    {
        for (var i = 0; i < 300; i++)
        {
            if (await rig.Db.ScalarAsync<long>("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") > 0)
                return;
            await Task.Delay(50);
        }
        throw new TimeoutException("Nobody is waiting for a lock.");
    }

    // Escenario: caduca una reserva olvidada y libera lo reservado; la prorrogada no
    [Fact]
    public async Task An_expired_reservation_is_released_with_reason_Expired_and_an_extended_one_is_kept()
    {
        await using var rig = await NewRigAsync();
        var forgotten = Guid.NewGuid();
        var extended = Guid.NewGuid();
        var live = Assert.IsType<QuotaReservationResult.Reserved>(await ReserveAsync(rig, extended, 20));
        Assert.IsType<QuotaReservationResult.Reserved>(await ReserveAsync(rig, forgotten, 60));
        await ExecAsync(rig, "UPDATE storage.quota_reservations SET \"ExpiresAt\" = now() - interval '1 minute'");
        await InScopeAsync(rig, async sp =>
        {
            await sp.GetRequiredService<IStorageIngestion>().ExtendQuotaReservationAsync(live.ReservationId, DateTimeOffset.UtcNow.AddHours(1), CancellationToken.None);
            return 0;
        });

        var result = await ExpireAsync(rig);

        Assert.Equal(new ExpireQuotaReservationsResult(1, 60, 0), result);
        Assert.Equal("Expired", await ReasonAsync(rig, forgotten));
        Assert.Equal("none", await ReasonAsync(rig, extended));
        Assert.Equal(20, await CounterAsync(rig, "Space", rig.Tree.Space.Id.Value));
        Assert.Equal(20, await CounterAsync(rig, "User", rig.Tree.Owner.Value));
        var record = Assert.Single(rig.Audit.Records, r => r.Action == StorageAuditActions.QuotaReservationsExpired);
        Assert.Equal(AuditPrincipalType.System, record.Principal.Type);
        Assert.Equal("1", record.Details["count"]);
        Assert.Equal("60", record.Details["bytes"]);
    }

    // Escenario: una pasada sin nada vencido no audita
    [Fact]
    public async Task A_pass_with_nothing_due_audits_nothing()
    {
        await using var rig = await NewRigAsync();
        Assert.IsType<QuotaReservationResult.Reserved>(await ReserveAsync(rig, Guid.NewGuid(), 30));

        var result = await ExpireAsync(rig);

        Assert.Equal(new ExpireQuotaReservationsResult(0, 0, 0), result);
        Assert.DoesNotContain(rig.Audit.Records, r => r.Action == StorageAuditActions.QuotaReservationsExpired);
        Assert.Equal(30, await CounterAsync(rig, "Space", rig.Tree.Space.Id.Value));
    }

    // Escenario: la version se crea justo cuando la reserva caduca
    [Fact]
    public async Task A_commit_and_the_expiry_of_its_reservation_at_once_leave_the_reserved_bytes_at_zero()
    {
        await using var rig = await NewRigAsync();
        var holder = Guid.NewGuid();
        var reserved = Assert.IsType<QuotaReservationResult.Reserved>(await ReserveAsync(rig, holder, 10));
        await ExecAsync(rig, "UPDATE storage.quota_reservations SET \"ExpiresAt\" = now() - interval '1 minute'");
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = 0;
        rig.Db.Hook.OnLock = async (point, _, _) =>
        {
            if (point == StorageLockPoints.Counter && Interlocked.Increment(ref first) == 1)
            {
                paused.SetResult();
                await resume.Task;
            }
        };

        var commit = Task.Run(() => CommitAsync(rig, "0123456789", reserved.ReservationId, 10));
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var expiry = Task.Run(() => ExpireAsync(rig));
        await WaitForLockWaiterAsync(rig);
        resume.SetResult();
        Assert.IsType<CommitVersionResult.Created>(await commit.WaitAsync(TimeSpan.FromSeconds(30)));
        await expiry.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(0, await CounterAsync(rig, "Space", rig.Tree.Space.Id.Value));
        Assert.Equal(0, await CounterAsync(rig, "User", rig.Tree.Owner.Value));
        Assert.Equal(10, await UsedAsync(rig, "Space", rig.Tree.Space.Id.Value));
        Assert.Equal(0, await rig.Db.ScalarAsync<long>("SELECT coalesce(sum(\"RemainingBytes\"), 0)::bigint FROM storage.quota_reservations WHERE \"State\" = 'Active'"));
    }

    // Escenario: el recalculo corrige lo reservado a partir de las reservas Active
    [Fact]
    public async Task RecomputeUsage_corrects_the_reserved_bytes_from_the_Active_reservations_and_audits_the_drift()
    {
        await using var rig = await NewRigAsync();
        Assert.IsType<QuotaReservationResult.Reserved>(await ReserveAsync(rig, Guid.NewGuid(), 20));
        var mb = 1024 * 1024;
        await ExecAsync(rig, $"UPDATE storage.usage_counters SET \"ReservedBytes\" = {70 * mb} WHERE \"ScopeType\" = 'Space' AND \"ScopeId\" = '{rig.Tree.Space.Id.Value}'");

        var result = await InScopeAsync(rig, sp => sp.GetRequiredService<StorageQuotas>().RecomputeUsageAsync(CancellationToken.None));

        Assert.True(result.Corrected >= 1);
        Assert.Equal(20, await CounterAsync(rig, "Space", rig.Tree.Space.Id.Value));
        Assert.Equal(20, await CounterAsync(rig, "User", rig.Tree.Owner.Value));
        var record = Assert.Single(rig.Audit.Records, r => r.Action == StorageAuditActions.UsageDriftCorrected && r.TargetId == rig.Tree.Space.Id.Value);
        Assert.Equal((20 - 70 * mb).ToString(System.Globalization.CultureInfo.InvariantCulture), record.Details["reservedDriftBytes"]);
    }

    // Escenario: eliminar un Espacio libera sus reservas
    [Fact]
    public async Task Processing_the_deletion_of_a_Space_releases_its_reservations_with_reason_SpaceDeleted_and_discounts_the_user()
    {
        await using var rig = await NewRigAsync();
        var holder = Guid.NewGuid();
        Assert.IsType<QuotaReservationResult.Reserved>(await ReserveAsync(rig, holder, 40));
        await DeleteSpaceAsync(rig);

        var result = await ProcessDeletionAsync(rig);

        Assert.Equal(1, result.SpacesCompleted);
        Assert.Equal("SpaceDeleted", await ReasonAsync(rig, holder));
        Assert.Equal(0, await ActiveCountAsync(rig));
        Assert.Equal(0, await CounterAsync(rig, "User", rig.Tree.Owner.Value));
    }

    // Escenario: reservar en un Espacio que se esta eliminando
    [Fact]
    public async Task Reserving_in_a_Space_being_deleted_is_SpaceDeleting_and_changes_nothing()
    {
        await using var rig = await NewRigAsync();
        await DeleteSpaceAsync(rig);

        var result = await ReserveAsync(rig, Guid.NewGuid(), 10);

        Assert.IsType<QuotaReservationResult.SpaceDeleting>(result);
        Assert.Equal(0, await rig.Db.ScalarAsync<long>("SELECT count(*) FROM storage.quota_reservations"));
        Assert.Equal(0, await CounterAsync(rig, "User", rig.Tree.Owner.Value));
    }

    // Escenario: reservar y eliminar el Espacio a la vez; no queda ninguna reserva Active
    [Fact]
    public async Task A_reservation_racing_the_deletion_of_its_Space_leaves_no_Active_reservation()
    {
        await using var rig = await NewRigAsync();
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = 0;
        rig.Db.Hook.OnLock = async (point, _, _) =>
        {
            if (point == StorageLockPoints.Counter && Interlocked.Increment(ref first) == 1)
            {
                paused.SetResult();
                await resume.Task;
            }
        };

        var reserve = Task.Run(() => ReserveAsync(rig, Guid.NewGuid(), 25));
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var delete = Task.Run(() => DeleteSpaceAsync(rig));
        await WaitForLockWaiterAsync(rig);
        resume.SetResult();
        Assert.IsType<QuotaReservationResult.Reserved>(await reserve.WaitAsync(TimeSpan.FromSeconds(30)));
        await delete.WaitAsync(TimeSpan.FromSeconds(30));
        await ProcessDeletionAsync(rig);

        Assert.Equal(0, await ActiveCountAsync(rig));
        Assert.Equal(0, await CounterAsync(rig, "User", rig.Tree.Owner.Value));
    }

    // Escenario: la reserva se libera aunque el contador del Espacio ya no exista
    [Fact]
    public async Task Releasing_without_the_Space_counter_releases_the_reservation_and_discounts_the_user()
    {
        await using var rig = await NewRigAsync();
        var holder = Guid.NewGuid();
        Assert.IsType<QuotaReservationResult.Reserved>(await ReserveAsync(rig, holder, 35));
        await ExecAsync(rig, $"DELETE FROM storage.usage_counters WHERE \"ScopeType\" = 'Space' AND \"ScopeId\" = '{rig.Tree.Space.Id.Value}'");

        var freed = await InScopeAsync(rig, sp => sp.GetRequiredService<IStorageIngestion>().ReleaseQuotaReservationAsync("BackupRun", holder, "Completed", CancellationToken.None));

        Assert.Equal(35, freed);
        Assert.Equal(0, await ActiveCountAsync(rig));
        Assert.Equal(0, await CounterAsync(rig, "User", rig.Tree.Owner.Value));
    }
}
