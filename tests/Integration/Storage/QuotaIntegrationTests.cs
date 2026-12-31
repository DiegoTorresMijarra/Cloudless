using System.Security.Cryptography;
using DeviceCloud.Adapters.BlobStore.FileSystem;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Quota;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0056 on PostgreSQL (ADR-0017, integration layer): both quotas in one transaction, the 100 % warning stored once under concurrent
/// rejections, a replacement in a full Space, the recomputation of a drifted counter and the user summary with the trash counting.
/// </summary>
public sealed class QuotaIntegrationTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    private sealed class AllowAll : IAuthorizationService
    {
        public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct) =>
            Task.FromResult<AuthorizationDecision>(new AuthorizationDecision.Allowed(false));
    }

    /// <summary>The storage tests do not need Identity: StorageQuotas only asks it for users the tests below never manage.</summary>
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

    private sealed class CapturingAudit(List<AuditRecord> records) : IAuditLog
    {
        public Task RecordAsync(AuditRecord record, CancellationToken ct)
        {
            lock (records)
                records.Add(record);
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingEvents(List<IStorageEvent> events) : IStorageEventPublisher
    {
        public Task PublishAsync(IStorageEvent @event, CancellationToken ct)
        {
            lock (events)
                events.Add(@event);
            return Task.CompletedTask;
        }
    }

    private sealed class Rig : IAsyncDisposable
    {
        public required StorageTestDatabase Db { get; init; }
        public required string Root { get; init; }
        public required List<AuditRecord> Audit { get; init; }
        public required List<IStorageEvent> Events { get; init; }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            try
            {
                Directory.Delete(Root, recursive: true);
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
        var root = Path.Combine(Path.GetTempPath(), "quota-" + Guid.NewGuid().ToString("N"));
        var audit = new List<AuditRecord>();
        var events = new List<IStorageEvent>();
        var db = await fixture.CreateAsync(services =>
        {
            QueriesOverService.Register(services);
            services.AddSingleton<IAuthorizationService>(new AllowAll());
            services.AddSingleton<DeviceCloud.Authorization.Contracts.IAdministrationScope>(new AllowAllAdministrationScope());
            services.AddSingleton<IIdentityQueries>(new NoIdentity());
            services.AddSingleton<IAuditLog>(new CapturingAudit(audit));
            services.AddSingleton<IStorageEventPublisher>(new CapturingEvents(events));
            services.AddSingleton<IBlobStore>(new FileSystemBlobStore(root));
        });
        return new Rig { Db = db, Root = root, Audit = audit, Events = events };
    }

    private static CurrentPrincipal Device(Guid? user = null) => new(DeviceCloud.Identity.Contracts.PrincipalType.Device, Phone, user ?? Lucia,
        DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);

    private static byte[] Content(char c, int size) => System.Text.Encoding.UTF8.GetBytes(new string(c, size));

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static async Task<CommitVersionResult> CommitAsync(Rig rig, Guid parent, string name, byte[] bytes, Guid? user = null, DateTimeOffset? mtime = null)
    {
        await using var scope = rig.Db.Scope();
        var ingestion = scope.ServiceProvider.GetRequiredService<IStorageIngestion>();
        await ingestion.StoreBlobAsync(Sha(bytes), new MemoryStream(bytes), bytes.Length, CancellationToken.None);
        return await ingestion.CommitVersionAsync(Device(user), new CommitVersionRequest(parent, name, Sha(bytes), bytes.Length, mtime ?? T10, Phone), CancellationToken.None);
    }

    private static Task<long> UsedAsync(Rig rig, string type, Guid id) =>
        rig.Db.ScalarAsync<long>($"SELECT coalesce(max(\"UsedBytes\"), 0)::bigint FROM storage.usage_counters WHERE \"ScopeType\" = '{type}' AND \"ScopeId\" = '{id}'");

    private static Task<int> ExecAsync(Rig rig, string sql) =>
        rig.Db.ScalarAsync<int>($"WITH u AS ({sql} RETURNING 1) SELECT count(*)::int FROM u");

    private static Task SetSpaceQuotaAsync(Rig rig, TreeDriver tree, long? quota) =>
        ExecAsync(rig, $"UPDATE storage.spaces SET \"QuotaBytes\" = {(quota?.ToString() ?? "NULL")} WHERE \"Id\" = '{tree.Space.Id.Value}'");

    private static Task SetUserQuotaAsync(Rig rig, Guid user, long quota) =>
        ExecAsync(rig, $"INSERT INTO storage.user_quotas (\"UserId\", \"QuotaBytes\") VALUES ('{user}', {quota}) ON CONFLICT (\"UserId\") DO UPDATE SET \"QuotaBytes\" = {quota}");

    private static Task<int> VersionCountAsync(Rig rig) => rig.Db.ScalarAsync<int>("SELECT count(*)::int FROM storage.file_versions");

    // Escenario: Versión rechazada por la cuota del usuario (el contador del Espacio ya sumado se deshace)
    [Fact]
    public async Task A_user_quota_rejection_undoes_the_space_counter_and_creates_nothing()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        await SetSpaceQuotaAsync(rig, tree, 1000);
        await SetUserQuotaAsync(rig, Lucia, 10);

        var result = await CommitAsync(rig, tree.Root.Id.Value, "big.bin", Content('a', 20));

        Assert.Equal("user", Assert.IsType<CommitVersionResult.QuotaExceeded>(result).Scope);
        Assert.Equal(0, await UsedAsync(rig, "Space", tree.Space.Id.Value));
        Assert.Equal(0, await UsedAsync(rig, "User", Lucia));
        Assert.Equal(0, await VersionCountAsync(rig));
        Assert.Equal(0, await rig.Db.ScalarAsync<int>("SELECT count(*)::int FROM storage.nodes WHERE \"Name\" = 'big.bin'"));
        Assert.Contains(rig.Audit, r => r.Action == StorageAuditActions.QuotaExceeded && r.Details["scope"] == "user" && r.TargetId == Lucia);
    }

    // Escenario: la cuota del Espacio rechaza y avisa al 80 % y al 100 %
    [Fact]
    public async Task The_space_quota_warns_at_80_and_fills_to_100_and_the_next_Version_is_rejected_without_a_second_warning()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        await SetSpaceQuotaAsync(rig, tree, 100);

        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, tree.Root.Id.Value, "a.bin", Content('a', 85)));
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, tree.Root.Id.Value, "b.bin", Content('b', 15)));
        Assert.IsType<CommitVersionResult.QuotaExceeded>(await CommitAsync(rig, tree.Root.Id.Value, "c.bin", Content('c', 1)));

        Assert.Equal([80, 100], rig.Events.OfType<QuotaThresholdReached>().Select(e => e.Percent).ToArray());
        Assert.Equal(100, await UsedAsync(rig, "Space", tree.Space.Id.Value));
    }

    // Escenario: aviso del 100 % al rechazar, una sola vez aunque haya rechazos concurrentes
    [Fact]
    public async Task Concurrent_rejections_publish_the_100_percent_warning_exactly_once()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        await SetSpaceQuotaAsync(rig, tree, 100);
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, tree.Root.Id.Value, "a.bin", Content('a', 95)));
        // 95 of 100 reached the 80 % warning; the 100 % has not been published yet.
        Assert.Equal(80, await rig.Db.ScalarAsync<int>($"SELECT \"WarnedThreshold\" FROM storage.usage_counters WHERE \"ScopeType\" = 'Space' AND \"ScopeId\" = '{tree.Space.Id.Value}'"));

        var results = await Within(Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            Task.Run(() => CommitAsync(rig, tree.Root.Id.Value, $"x{i}.bin", Content((char)('d' + i), 10))))));

        Assert.All(results, r => Assert.Equal("space", Assert.IsType<CommitVersionResult.QuotaExceeded>(r).Scope));
        Assert.Single(rig.Events.OfType<QuotaThresholdReached>(), e => e.Percent == 100);
        Assert.Equal(8, rig.Audit.Count(r => r.Action == StorageAuditActions.QuotaExceeded));
        Assert.Equal(100, await rig.Db.ScalarAsync<int>($"SELECT \"WarnedThreshold\" FROM storage.usage_counters WHERE \"ScopeType\" = 'Space' AND \"ScopeId\" = '{tree.Space.Id.Value}'"));
        Assert.Equal(95, await UsedAsync(rig, "Space", tree.Space.Id.Value));
    }

    private static Task<T> Within<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(60));

    // Escenario: reemplazo sin versionado con la cuota llena
    [Fact]
    public async Task Replacing_without_versioning_in_a_full_space_charges_only_the_net_delta()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        await ExecAsync(rig,
            "INSERT INTO storage.node_versioning_overrides (\"NodeId\", \"VersioningEnabled\", \"MaxVersions\", \"MaxAgeDays\", \"SetAt\", \"SetByType\", \"SetById\", \"SetByUserId\") " +
            $"VALUES ('{tree.Root.Id.Value}', false, NULL, NULL, now(), 'User', '{Lucia}', '{Lucia}')");
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, tree.Root.Id.Value, "doc.txt", Content('a', 100), mtime: T10.AddHours(-1)));
        await SetSpaceQuotaAsync(rig, tree, 100);

        var same = await CommitAsync(rig, tree.Root.Id.Value, "doc.txt", Content('b', 100));
        var bigger = await CommitAsync(rig, tree.Root.Id.Value, "doc.txt", Content('c', 101), mtime: T10.AddHours(1));

        Assert.IsType<CommitVersionResult.Created>(same);
        Assert.Equal("space", Assert.IsType<CommitVersionResult.QuotaExceeded>(bigger).Scope);
        Assert.Equal(100, await UsedAsync(rig, "Space", tree.Space.Id.Value));
        Assert.Equal(100, await UsedAsync(rig, "User", Lucia));
        Assert.Equal(1, await VersionCountAsync(rig));
    }

    // Escenario: deriva corregida
    [Fact]
    public async Task RecomputeUsage_corrects_a_drifted_counter_and_audits_the_drift_by_the_system()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, tree.Root.Id.Value, "a.bin", Content('a', 40)));
        await ExecAsync(rig, $"UPDATE storage.usage_counters SET \"UsedBytes\" = 999 WHERE \"ScopeType\" = 'Space' AND \"ScopeId\" = '{tree.Space.Id.Value}'");

        await using var scope = rig.Db.Scope();
        var result = await scope.ServiceProvider.GetRequiredService<StorageQuotas>().RecomputeUsageAsync(CancellationToken.None);

        Assert.Equal(1, result.Corrected);
        Assert.Equal(40, await UsedAsync(rig, "Space", tree.Space.Id.Value));
        var record = Assert.Single(rig.Audit, r => r.Action == StorageAuditActions.UsageDriftCorrected);
        Assert.Equal(tree.Space.Id.Value, record.TargetId);
        Assert.Equal(("space", "-959"), (record.Details["scopeType"], record.Details["driftBytes"]));
        Assert.Equal(AuditPrincipalType.System, record.Principal.Type);
    }

    // Escenario: la papelera cuenta
    [Fact]
    public async Task The_user_summary_still_counts_what_is_in_the_trash_and_lists_the_spaces_of_the_user()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var folder = await tree.AddAsync(tree.Root, "docs");
        await SetUserQuotaAsync(rig, Lucia, 1000);
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, folder.Id.Value, "a.bin", Content('a', 300)));
        await using (var scope = rig.Db.Scope())
        {
            await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(token =>
                scope.ServiceProvider.GetRequiredService<INodeRepository>().TrashSubtreeAsync(folder.Id,
                    new PrincipalRef(DeviceCloud.Storage.Domain.PrincipalType.User, Lucia, new UserId(Lucia)), T10, token), CancellationToken.None);
        }

        await using var read = rig.Db.Scope();
        var summary = await read.ServiceProvider.GetRequiredService<IStorageQueries>().GetUserStorageSummaryAsync(Lucia, CancellationToken.None);

        Assert.Equal((300L, (long?)1000), (summary.UsedBytes, summary.QuotaBytes));
        var owner = await read.ServiceProvider.GetRequiredService<IStorageQueries>().GetUserStorageSummaryAsync(tree.Owner.Value, CancellationToken.None);
        var space = Assert.Single(owner.Spaces);
        Assert.Equal((tree.Space.Id.Value, 300L), (space.Id, space.UsedBytes));
    }

    // Hallazgo 2 en PostgreSQL: el umbral avisado por encima del uso real no tapa el aviso del 80 %.
    [Fact]
    public async Task Raising_the_quota_and_rejecting_a_big_file_at_half_usage_do_not_hide_the_next_80_percent_warning()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        await SetSpaceQuotaAsync(rig, tree, 100);
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, tree.Root.Id.Value, "a.bin", Content('a', 85)));
        await SetSpaceQuotaAsync(rig, tree, 1000);
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, tree.Root.Id.Value, "b.bin", Content('b', 800)));
        Assert.Equal([80, 80], rig.Events.OfType<QuotaThresholdReached>().Select(e => e.Percent).ToArray());

        // The same at half the quota: the rejection stores 100, the next Version that reaches 80 % still warns.
        var other = await new TreeDriver(rig.Db).CreateSpaceAsync("Otro");
        await SetSpaceQuotaAsync(rig, other, 100);
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, other.Root.Id.Value, "c.bin", Content('c', 50)));
        Assert.IsType<CommitVersionResult.QuotaExceeded>(await CommitAsync(rig, other.Root.Id.Value, "huge.bin", Content('d', 60)));
        rig.Events.Clear();
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, other.Root.Id.Value, "e.bin", Content('e', 35)));

        var reached = Assert.Single(rig.Events.OfType<QuotaThresholdReached>());
        Assert.Equal((80, other.Space.Id.Value), (reached.Percent, reached.ScopeId));
    }

    [Fact]
    public async Task RecomputeUsage_lowers_a_stale_warned_threshold_to_the_real_level()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        await SetSpaceQuotaAsync(rig, tree, 100);
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, tree.Root.Id.Value, "a.bin", Content('a', 40)));
        await ExecAsync(rig, $"UPDATE storage.usage_counters SET \"UsedBytes\" = 99, \"WarnedThreshold\" = 100 WHERE \"ScopeType\" = 'Space' AND \"ScopeId\" = '{tree.Space.Id.Value}'");

        await using (var scope = rig.Db.Scope())
            await scope.ServiceProvider.GetRequiredService<StorageQuotas>().RecomputeUsageAsync(CancellationToken.None);

        Assert.Equal(40, await UsedAsync(rig, "Space", tree.Space.Id.Value));
        Assert.True(await rig.Db.ScalarAsync<bool>($"SELECT \"WarnedThreshold\" IS NULL FROM storage.usage_counters WHERE \"ScopeType\" = 'Space' AND \"ScopeId\" = '{tree.Space.Id.Value}'"));
    }

    // Hallazgo 11: dos cambios de la cuota del mismo usuario se serializan y el segundo ve el valor del primero.
    [Fact]
    public async Task Two_concurrent_changes_of_a_user_quota_are_serialized_and_the_second_reads_the_value_of_the_first()
    {
        await using var rig = await NewRigAsync();
        var user = new UserId(Guid.NewGuid());
        var firstHasRead = new TaskCompletionSource();
        var release = new TaskCompletionSource();

        var first = Task.Run(async () =>
        {
            await using var s = rig.Db.Scope();
            var quotas = s.ServiceProvider.GetRequiredService<IUserQuotaRepository>();
            return await s.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async token =>
            {
                var before = (await quotas.GetForUpdateAsync(user, token))?.QuotaBytes;
                firstHasRead.SetResult();
                await release.Task;
                await quotas.SetAsync(new UserQuota(user, 111), token);
                return before;
            }, CancellationToken.None);
        });
        await firstHasRead.Task;
        var second = Task.Run(async () =>
        {
            await using var s = rig.Db.Scope();
            var quotas = s.ServiceProvider.GetRequiredService<IUserQuotaRepository>();
            return await s.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async token =>
            {
                var before = (await quotas.GetForUpdateAsync(user, token))?.QuotaBytes;
                await quotas.SetAsync(new UserQuota(user, 222), token);
                return before;
            }, CancellationToken.None);
        });

        await Task.Delay(500);
        Assert.False(second.IsCompleted, "the second writer must wait for the first one");
        release.SetResult();

        Assert.Null(await Within(first));
        Assert.Equal(111L, await Within(second));
    }
}
