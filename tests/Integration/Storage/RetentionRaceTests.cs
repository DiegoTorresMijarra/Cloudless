using System.Security.Cryptography;
using DeviceCloud.Adapters.BlobStore.FileSystem;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Storage.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0060 against a real <c>CommitVersion</c> (storage.md 6.8): a retention batch that holds the Node of a File makes the commit of a new Version
/// wait for it, and afterwards the File has a single current Version and the counters add up.
/// </summary>
public sealed class RetentionRaceTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    private static readonly DateTimeOffset Now = TreeDriver.Now;

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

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

    private sealed class Sink : IAuditLog, IStorageEventPublisher
    {
        public Task RecordAsync(AuditRecord record, CancellationToken ct) => Task.CompletedTask;
        public Task PublishAsync(IStorageEvent @event, CancellationToken ct) => Task.CompletedTask;
    }

    private static Task<T> Within<T>(Task<T> task, int seconds = 30) => task.WaitAsync(TimeSpan.FromSeconds(seconds));

    private static Task Within(Task task, int seconds = 30) => task.WaitAsync(TimeSpan.FromSeconds(seconds));

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Fact]
    public async Task A_commit_waits_for_the_retention_batch_that_holds_the_File_and_then_the_File_keeps_one_current_Version_and_the_counters_add_up()
    {
        var root = Path.Combine(Path.GetTempPath(), "retention-race-" + Guid.NewGuid().ToString("N"));
        var sink = new Sink();
        await using var db = await fixture.CreateAsync(services =>
        {
            services.AddSingleton<TimeProvider>(new FixedClock(Now));
            QueriesOverService.Register(services);
            services.AddSingleton<IAuthorizationService>(new AllowAll());
            services.AddSingleton<DeviceCloud.Authorization.Contracts.IAdministrationScope>(new AllowAllAdministrationScope());
            services.AddSingleton<IIdentityQueries>(new NoIdentity());
            services.AddSingleton<IAuditLog>(sink);
            services.AddSingleton<IStorageEventPublisher>(sink);
            services.AddSingleton<IBlobStore>(new FileSystemBlobStore(root));
        });
        try
        {
            var tree = await new TreeDriver(db).CreateSpaceAsync();
            var file = await tree.AddAsync(tree.Root, "doc.txt", NodeKind.File);
            await SeedAsync(db, tree, file, nonCurrent: 13);

            var held = Signal();
            var release = Signal();
            var paused = 0;
            db.Hook.OnLock = async (point, key, _) =>
            {
                if (point == StorageLockPoints.OrderedNode && key.Equals(file.Id.Value.ToString("D"), StringComparison.OrdinalIgnoreCase)
                    && Interlocked.Exchange(ref paused, 1) == 0)
                {
                    held.TrySetResult();
                    await release.Task;
                }
            };

            var retention = Task.Run(async () =>
            {
                await using var scope = db.Scope();
                return await scope.ServiceProvider.GetRequiredService<RunRetention>().ExecuteAsync(CancellationToken.None);
            });
            await Within(held.Task);

            var bytes = System.Text.Encoding.UTF8.GetBytes("seven!!");
            var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var phone = Guid.NewGuid();
            var commit = Task.Run(async () =>
            {
                await using var scope = db.Scope();
                var ingestion = scope.ServiceProvider.GetRequiredService<IStorageIngestion>();
                await ingestion.StoreBlobAsync(sha, new MemoryStream(bytes), bytes.Length, CancellationToken.None);
                var principal = new CurrentPrincipal(DeviceCloud.Identity.Contracts.PrincipalType.Device, phone, tree.Owner.Value,
                    DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);
                return await ingestion.CommitVersionAsync(principal, new CommitVersionRequest(tree.Root.Id.Value, "doc.txt", sha, bytes.Length, Now, phone), CancellationToken.None);
            });

            // The retention holds the File: the commit queues behind it instead of finishing.
            await Task.Delay(1500);
            Assert.False(commit.IsCompleted);
            Assert.False(retention.IsCompleted);

            release.TrySetResult();
            var purged = await Within(retention);
            Assert.IsType<CommitVersionResult.Created>(await Within(commit));

            Assert.Equal(3, purged.VersionsPurged);
            Assert.Equal(1, await db.ScalarAsync<int>($"SELECT count(*)::int FROM storage.file_versions WHERE \"NodeId\" = '{file.Id.Value}' AND \"IsCurrent\""));
            Assert.Equal(12, await db.ScalarAsync<int>($"SELECT count(*)::int FROM storage.file_versions WHERE \"NodeId\" = '{file.Id.Value}'"));
            // 14 Versions of 10 bytes, 3 purged, 7 bytes committed.
            var expected = 14 * 10L - 30 + bytes.Length;
            Assert.Equal(expected, await db.ScalarAsync<long>($"SELECT coalesce(sum(\"Size\"), 0)::bigint FROM storage.file_versions WHERE \"NodeId\" = '{file.Id.Value}'"));
            Assert.Equal(expected, await db.ScalarAsync<long>($"SELECT coalesce(max(\"UsedBytes\"), 0)::bigint FROM storage.usage_counters WHERE \"ScopeType\" = 'Space' AND \"ScopeId\" = '{tree.Space.Id.Value}'"));
            Assert.Equal(expected, await db.ScalarAsync<long>($"SELECT coalesce(max(\"UsedBytes\"), 0)::bigint FROM storage.usage_counters WHERE \"ScopeType\" = 'User' AND \"ScopeId\" = '{tree.Owner.Value}'"));
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static async Task SeedAsync(StorageTestDatabase db, TreeDriver tree, Node file, int nonCurrent)
    {
        await using var scope = db.Scope();
        var sp = scope.ServiceProvider;
        await sp.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
        {
            for (var i = 0; i <= nonCurrent; i++)
            {
                var hash = new BlobHash((0xABC000 + i).ToString("x").PadLeft(64, '0'));
                await sp.GetRequiredService<IBlobIndex>().ReserveAsync(hash, 10, Now, ct);
                await sp.GetRequiredService<IBlobIndex>().ConfirmAsync(hash, Now, ct);
                var by = new PrincipalRef(DeviceCloud.Storage.Domain.PrincipalType.User, tree.Owner.Value, tree.Owner);
                var current = i == nonCurrent;
                var at = Now.AddDays(-400 - (nonCurrent - i));
                await sp.GetRequiredService<IFileVersionRepository>().AddAsync(
                    new FileVersion(FileVersionId.New(), file.Id, hash, 10, at, at, by, null, current, current ? null : Now.AddDays(-(nonCurrent - i))), ct);
            }
            var total = 10L * (nonCurrent + 1);
            await sp.GetRequiredService<IUsageCounterStore>().TryAddAsync(UsageScope.ForSpace(tree.Space.Id), total, null, ct);
            await sp.GetRequiredService<IUsageCounterStore>().TryAddAsync(UsageScope.ForUser(tree.Owner), total, null, ct);
            return 0;
        }, CancellationToken.None);
    }
}
