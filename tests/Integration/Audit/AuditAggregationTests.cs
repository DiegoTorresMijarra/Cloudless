using DeviceCloud.Audit.Application;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Audit.Infrastructure;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Storage.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;

namespace DeviceCloud.Integration.Tests.Audit;

/// <summary>Issue 0089: new columns, aggregation of repeated entries (PostgreSQL, Testcontainers), migration of existing rows and the setting check.</summary>
public sealed class AuditAggregationTests(AuditDatabaseFixture fixture) : IClassFixture<AuditDatabaseFixture>
{
    private static readonly DateTimeOffset At = new(2026, 12, 8, 12, 0, 5, TimeSpan.Zero);
    private static readonly Guid UserId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid SpaceId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Fotos = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid Docs = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private sealed class FakeQueries(Func<Guid, NodeLocation?> locate) : IStorageQueries
    {
        public Task<IReadOnlyList<ActiveQuotaReservationDetail>> ListActiveQuotaReservationsByScopeAsync(Guid? spaceId, Guid? userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> GetVersionNodeIdAsync(Guid versionId, CancellationToken ct) => throw new NotSupportedException();
        public Task<NodeLocation?> GetNodeLocationAsync(Guid nodeId, CancellationToken ct) => Task.FromResult(locate(nodeId));
        public Task<IReadOnlyList<Guid>> GetAncestorIdsAsync(Guid nodeId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> IsInSubtreeAsync(Guid nodeId, IReadOnlyCollection<Guid> roots, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>> ListDeviceRootIdsAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<UserStorageSummary> GetUserStorageSummaryAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>> ListSpaceIdsOwnedByAsync(IReadOnlyCollection<Guid> ownerUserIds, CancellationToken ct) => throw new NotSupportedException();
        public Task<StorageSpaceSummary?> GetSpaceSummaryAsync(Guid spaceId, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<Guid>> ListSubtreeNodeIdsAsync(Guid rootId, Guid? cursor, int limit, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, string>> GetNodeNamesAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> GetAncestorIdsManyAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, NodeLocation>> GetNodeLocationsManyAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct) => throw new NotSupportedException();

    }

    private async Task<(AuditTestModule Module, ServiceProvider Provider)> CreateAsync(bool migrate, Func<Guid, NodeLocation?>? locate = null)
    {
        var connectionString = await fixture.CreateDatabaseAsync();
        var logs = new CapturingLoggerProvider();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(logs));
        services.AddAuditModule(o => o.ConnectionString = connectionString);
        if (locate is not null) services.AddScoped<IStorageQueries>(_ => new FakeQueries(locate));
        var provider = services.BuildServiceProvider();
        if (migrate) await provider.GetRequiredService<AuditMigrator>().MigrateAsync(CancellationToken.None);
        return (new AuditTestModule(provider, connectionString, logs), provider);
    }

    private static NodeLocation? InSpace(Guid _) => new(SpaceId, UserId, StorageNodeKind.File, null, StorageNodeState.Active);

    private static AuditRecord Record(string action, Guid? node = null, string? source = "203.0.113.7", DateTimeOffset? at = null,
        AuditOutcome outcome = AuditOutcome.Denied, Dictionary<string, string>? details = null) =>
        new(at ?? At, AuditPrincipal.User(UserId), action, outcome, node, null, details ?? [], source);

    private static Task<List<Dictionary<string, object?>>> Entries(AuditTestModule module) => module.QueryAsync(
        "SELECT \"Action\", \"NodeId\", \"SpaceId\", \"SourceAddress\", \"RepeatCount\", \"At\", \"LastAt\", \"AggregationKey\", \"WindowStart\", \"PrincipalUserId\", \"Outcome\" " +
        "FROM audit.audit_entries ORDER BY \"At\", \"NodeId\", \"SourceAddress\"");

    private static DateTimeOffset Utc(object? value) => new((DateTime)value!, TimeSpan.Zero);

    // Escenario: tres denegaciones en la misma ventana
    [Fact]
    public async Task Three_denials_in_the_same_window_make_one_entry_with_the_last_instant()
    {
        var (module, _) = await CreateAsync(true);
        await using var _m = module;

        foreach (var seconds in new[] { 0, 10, 20 })
            await module.Log.RecordAsync(Record("storage.access.denied", Fotos, at: At.AddSeconds(seconds)), CancellationToken.None);

        var row = Assert.Single(await Entries(module));
        Assert.Equal(3, row["RepeatCount"]);
        Assert.Equal(At, Utc(row["At"]));
        Assert.Equal(At.AddSeconds(20), Utc(row["LastAt"]));
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero), Utc(row["WindowStart"]));
        Assert.Equal(UserId, row["PrincipalUserId"]);
    }

    // Issue 0185: the content reads of a restore keep one entry per window with the sum of what was served
    [Fact]
    public async Task Content_reads_in_the_same_window_add_up_their_count_and_bytes()
    {
        var (module, _) = await CreateAsync(true);
        await using var _m = module;

        foreach (var bytes in new[] { "10", "3000000000", "5" })
            await module.Log.RecordAsync(Record("backup.restore.content_read", Fotos, outcome: AuditOutcome.Succeeded,
                details: new() { ["count"] = "1", ["bytes"] = bytes }), CancellationToken.None);

        var row = Assert.Single(await module.QueryAsync(
            "SELECT \"RepeatCount\", \"Details\" #>> '{data,count}' AS count, \"Details\" #>> '{data,bytes}' AS bytes FROM audit.audit_entries"));
        Assert.Equal((3, "3", "3000000015"), ((int)row["RepeatCount"]!, (string)row["count"]!, (string)row["bytes"]!));
    }

    // Escenario: Nodos distintos
    [Fact]
    public async Task Denials_on_different_nodes_make_two_entries()
    {
        var (module, _) = await CreateAsync(true);
        await using var _m = module;

        await module.Log.RecordAsync(Record("storage.access.denied", Fotos), CancellationToken.None);
        await module.Log.RecordAsync(Record("storage.access.denied", Docs), CancellationToken.None);

        var rows = await Entries(module);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(1, r["RepeatCount"]));
    }

    // Escenario: la misma denegación en ventanas distintas
    [Fact]
    public async Task The_same_denial_in_a_later_window_makes_a_new_entry()
    {
        var (module, _) = await CreateAsync(true);
        await using var _m = module;

        await module.Log.RecordAsync(Record("storage.access.denied", Fotos), CancellationToken.None);
        await module.Log.RecordAsync(Record("storage.access.denied", Fotos, at: At.AddSeconds(60)), CancellationToken.None);

        Assert.Equal(2, (await Entries(module)).Count);
    }

    // Escenario: veinte accesos de superadmin a dos Nodos del mismo Espacio
    [Fact]
    public async Task Twenty_superadmin_accesses_on_two_nodes_make_two_entries_with_space()
    {
        var (module, _) = await CreateAsync(true, InSpace);
        await using var _m = module;

        for (var i = 0; i < 10; i++)
        {
            await module.Log.RecordAsync(Record("storage.superadmin.access", Fotos, outcome: AuditOutcome.Succeeded, at: At.AddSeconds(i)), CancellationToken.None);
            await module.Log.RecordAsync(Record("storage.superadmin.access", Docs, outcome: AuditOutcome.Succeeded, at: At.AddSeconds(i)), CancellationToken.None);
        }

        var rows = await Entries(module);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Equal(10, r["RepeatCount"]);
            Assert.Equal(SpaceId, r["SpaceId"]);
        });
        Assert.Equal(new[] { Fotos, Docs }.Order(), rows.Select(r => (Guid)r["NodeId"]!).Order());
    }

    // Escenario: direcciones de origen distintas
    [Fact]
    public async Task Different_source_addresses_make_two_entries()
    {
        var (module, _) = await CreateAsync(true);
        await using var _m = module;

        await module.Log.RecordAsync(Record("storage.access.denied", Fotos, "203.0.113.7"), CancellationToken.None);
        await module.Log.RecordAsync(Record("storage.access.denied", Fotos, "198.51.100.9"), CancellationToken.None);

        Assert.Equal(2, (await Entries(module)).Count);
    }

    // Escenarios: login fallido y mutaciones no se agregan
    [Fact]
    public async Task Failed_logins_and_mutations_are_never_aggregated()
    {
        var (module, _) = await CreateAsync(true);
        await using var _m = module;

        for (var i = 0; i < 3; i++)
            await module.Log.RecordAsync(Record("identity.login.failed", outcome: AuditOutcome.Failed), CancellationToken.None);
        for (var i = 0; i < 2; i++)
            await module.Log.RecordAsync(Record("storage.node.created", Fotos, outcome: AuditOutcome.Succeeded), CancellationToken.None);
        for (var i = 0; i < 2; i++)
            await module.Log.RecordAsync(Record("storage.version.created", Fotos, outcome: AuditOutcome.Succeeded), CancellationToken.None);

        var rows = await Entries(module);
        Assert.Equal(7, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Equal(1, r["RepeatCount"]);
            Assert.Null(r["AggregationKey"]);
            Assert.Null(r["WindowStart"]);
        });
    }

    // Escenario: diez denegaciones idénticas en paralelo
    [Fact]
    public async Task Ten_identical_denials_in_parallel_make_one_entry_with_count_ten()
    {
        var (module, _) = await CreateAsync(true);
        await using var _m = module;

        await Task.WhenAll(Enumerable.Range(0, 10).Select(i =>
            module.Log.RecordAsync(Record("storage.access.denied", Fotos, at: At.AddSeconds(i)), CancellationToken.None)));

        var row = Assert.Single(await Entries(module));
        Assert.Equal(10, row["RepeatCount"]);
        Assert.Equal(At.AddSeconds(9), Utc(row["LastAt"]));
        Assert.DoesNotContain(module.Logs.Entries, e => e.Message.StartsWith("Audit entry lost"));
    }

    // Carrera forzada: otra transacción tiene insertada (sin confirmar) la clave; el insert espera en el índice y luego suma
    [Fact]
    public async Task A_writer_waiting_on_an_uncommitted_row_of_the_same_key_adds_to_it()
    {
        var (module, _) = await CreateAsync(true);
        await using var _m = module;
        var record = Record("storage.access.denied", Fotos);
        var slot = AuditAggregation.TryCompute(record, AuditAggregationSettings.Default)!;

        await using var connection = new NpgsqlConnection(module.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var insert = new NpgsqlCommand(
            "INSERT INTO audit.audit_entries (\"Id\",\"At\",\"PrincipalType\",\"PrincipalId\",\"Action\",\"NodeId\",\"Details\",\"Outcome\",\"AggregationKey\",\"WindowStart\",\"RepeatCount\",\"LastAt\") " +
            "VALUES (@id,@at,'User',@u,'storage.access.denied',@n,'{}'::jsonb,'Denied',@k,@w,1,@at)", connection, transaction))
        {
            insert.Parameters.AddWithValue("id", Guid.NewGuid());
            insert.Parameters.AddWithValue("at", At);
            insert.Parameters.AddWithValue("u", UserId);
            insert.Parameters.AddWithValue("n", Fotos);
            insert.Parameters.AddWithValue("k", slot.Key);
            insert.Parameters.AddWithValue("w", slot.WindowStart);
            await insert.ExecuteNonQueryAsync();
        }

        var pending = module.Log.RecordAsync(record with { At = At.AddSeconds(5) }, CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!timeout.IsCancellationRequested)
        {
            var waiting = await module.QueryAsync("SELECT 1 FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND datname = current_database()");
            if (waiting.Count > 0) break;
            Assert.False(pending.IsCompleted, "The writer must wait for the uncommitted row of the same key.");
            await Task.Yield();
        }

        await transaction.CommitAsync();
        await pending;

        var row = Assert.Single(await Entries(module));
        Assert.Equal(2, row["RepeatCount"]);
        Assert.Equal(At.AddSeconds(5), Utc(row["LastAt"]));
    }

    // Columnas: SpaceId resuelto desde el Nodo, PrincipalUserId, Outcome, SourceAddress
    [Fact]
    public async Task Entries_store_space_resolved_from_the_node_and_the_new_columns()
    {
        var (module, _) = await CreateAsync(true, InSpace);
        await using var _m = module;
        var onBehalf = Guid.NewGuid();
        var target = Guid.NewGuid();

        await module.Log.RecordAsync(new AuditRecord(At, AuditPrincipal.Token(Guid.NewGuid(), onBehalf), "storage.node.created",
            AuditOutcome.Succeeded, Fotos, target, new Dictionary<string, string>(), "203.0.113.7"), CancellationToken.None);

        var row = Assert.Single(await module.QueryAsync(
            "SELECT \"SpaceId\", \"PrincipalUserId\", \"Outcome\", \"SourceAddress\", \"TargetId\", \"LastAt\", \"RepeatCount\" FROM audit.audit_entries"));
        Assert.Equal(SpaceId, row["SpaceId"]);
        Assert.Equal(onBehalf, row["PrincipalUserId"]);
        Assert.Equal("Succeeded", row["Outcome"]);
        Assert.Equal("203.0.113.7", row["SourceAddress"]);
        Assert.Equal(target, row["TargetId"]);
        Assert.Equal(At, Utc(row["LastAt"]));
        Assert.Equal(1, row["RepeatCount"]);
    }

    [Fact]
    public async Task Without_storage_queries_registered_the_entry_is_written_without_space()
    {
        var (module, _) = await CreateAsync(true);
        await using var _m = module;

        await module.Log.RecordAsync(Record("storage.node.created", Fotos, outcome: AuditOutcome.Succeeded), CancellationToken.None);

        Assert.Null(Assert.Single(await Entries(module))["SpaceId"]);
    }

    [Fact]
    public async Task A_node_that_does_not_exist_leaves_the_space_empty()
    {
        var (module, _) = await CreateAsync(true, _ => null);
        await using var _m = module;

        await module.Log.RecordAsync(Record("storage.node.created", Fotos, outcome: AuditOutcome.Succeeded), CancellationToken.None);

        Assert.Null(Assert.Single(await Entries(module))["SpaceId"]);
    }

    [Fact]
    public async Task The_new_indexes_exist_and_the_unique_one_is_partial()
    {
        var (module, _) = await CreateAsync(true);
        await using var _m = module;

        var indexes = await module.QueryAsync("SELECT indexname, indexdef FROM pg_indexes WHERE schemaname = 'audit' AND tablename = 'audit_entries'");
        var defs = indexes.ToDictionary(r => (string)r["indexname"]!, r => (string)r["indexdef"]!);

        Assert.Contains("(\"SpaceId\", \"At\")", defs["IX_audit_entries_SpaceId_At"]);
        Assert.Contains("(\"PrincipalUserId\", \"At\")", defs["IX_audit_entries_PrincipalUserId_At"]);
        Assert.Contains("(\"TargetId\", \"At\")", defs["IX_audit_entries_TargetId_At"]);
        Assert.Contains("(\"At\")", defs["IX_audit_entries_At"]);
        var unique = defs["IX_audit_entries_AggregationKey_WindowStart"];
        Assert.Contains("UNIQUE", unique);
        Assert.Contains("WHERE", unique);
    }

    // Fallo de la base de auditoría con una acción agregable: no afecta al caso de uso
    [Fact]
    public async Task A_storage_failure_on_an_aggregated_action_does_not_propagate()
    {
        var (module, _) = await CreateAsync(true);
        await using var _m = module;
        await module.ExecuteAsync("DROP TABLE audit.audit_entries");

        await module.Log.RecordAsync(Record("storage.access.denied", Fotos), CancellationToken.None);

        var error = Assert.Single(module.Logs.Entries, e => e.Message.StartsWith("Audit entry lost"));
        Assert.Equal("storage.access.denied", error.State["Action"]);
    }

    // Migración con datos de E1 y E2
    [Fact]
    public async Task Migration_keeps_existing_rows_readable_and_copies_values_from_details()
    {
        var (module, provider) = await CreateAsync(false);
        await using var _m = module;
        var factory = provider.GetRequiredService<IDbContextFactory<AuditDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.MigrateAsync("20261126125921_InitialAudit");

        var target = Guid.NewGuid();
        var onBehalf = Guid.NewGuid();
        var (e1, e2, e3, e4) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var old = new DateTimeOffset(2026, 11, 20, 8, 30, 0, TimeSpan.Zero);
        await module.ExecuteAsync(
            "INSERT INTO audit.audit_entries (\"Id\",\"At\",\"PrincipalType\",\"PrincipalId\",\"Action\",\"NodeId\",\"Details\") VALUES " +
            $"('{e1}','{old:O}','Anonymous',NULL,'identity.login.failed',NULL,'{{\"outcome\":\"Failed\",\"sourceAddress\":\"203.0.113.7\",\"data\":{{\"reason\":\"bad_password\"}}}}')," +
            $"('{e2}','{old:O}','User','{UserId}','identity.password.changed',NULL,'{{\"outcome\":\"Succeeded\",\"targetId\":\"{target}\",\"data\":{{}}}}')," +
            $"('{e3}','{old:O}','Token','{Guid.NewGuid()}','storage.node.created','{Fotos}','{{\"outcome\":\"Succeeded\",\"onBehalfOfUserId\":\"{onBehalf}\",\"data\":{{}}}}')," +
            $"('{e4}','{old:O}','System',NULL,'identity.recovery.used',NULL,'{{\"outcome\":\"Succeeded\",\"data\":{{}}}}')");

        await provider.GetRequiredService<AuditMigrator>().MigrateAsync(CancellationToken.None);

        var rows = (await module.QueryAsync(
            "SELECT \"Id\",\"Outcome\",\"TargetId\",\"SourceAddress\",\"SpaceId\",\"PrincipalUserId\",\"AggregationKey\",\"WindowStart\",\"RepeatCount\",\"LastAt\",\"At\",\"Details\"->'data' AS data " +
            "FROM audit.audit_entries")).ToDictionary(r => (Guid)r["Id"]!);
        Assert.Equal(4, rows.Count);

        Assert.Equal("Failed", rows[e1]["Outcome"]);
        Assert.Equal("203.0.113.7", rows[e1]["SourceAddress"]);
        Assert.Null(rows[e1]["PrincipalUserId"]);
        Assert.Equal("Succeeded", rows[e2]["Outcome"]);
        Assert.Equal(target, rows[e2]["TargetId"]);
        Assert.Equal(UserId, rows[e2]["PrincipalUserId"]);
        Assert.Equal(onBehalf, rows[e3]["PrincipalUserId"]);
        Assert.Null(rows[e4]["PrincipalUserId"]);
        Assert.All(rows.Values, r =>
        {
            Assert.Equal(1, r["RepeatCount"]);
            Assert.Equal(old, Utc(r["LastAt"]));
            Assert.Null(r["SpaceId"]);
            Assert.Null(r["AggregationKey"]);
            Assert.Null(r["WindowStart"]);
        });

        // the old rows stay readable and the module keeps writing next to them
        await module.Log.RecordAsync(Record("storage.access.denied", Fotos), CancellationToken.None);
        Assert.Equal(5, (await module.QueryAsync("SELECT 1 FROM audit.audit_entries")).Count);
    }

    // Escenario: ajuste no válido, el Host no arranca
    private static WebApplicationFactory<Program> Host(string value) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("Audit:DenialAggregationWindow", value));

    private static IEnumerable<Exception> Chain(Exception? e)
    {
        for (; e is not null; e = e.InnerException) yield return e;
    }

    [Theory]
    [InlineData("00:00:01")]
    [InlineData("1 s")]
    public async Task An_invalid_denial_window_stops_the_host_naming_the_setting(string value)
    {
        await using var factory = Host(value);

        var error = await Assert.ThrowsAnyAsync<Exception>(() => Task.Run(() => factory.CreateClient()));

        Assert.Contains(Chain(error), e => e.Message.Contains("Audit:DenialAggregationWindow"));
    }

    [Fact]
    public async Task An_invalid_privileged_access_window_stops_the_host_naming_the_setting()
    {
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            b.UseSetting("Audit:PrivilegedAccessAggregationWindow", "00:00:30"));

        var error = await Assert.ThrowsAnyAsync<Exception>(() => Task.Run(() => factory.CreateClient()));

        Assert.Contains(Chain(error), e => e.Message.Contains("Audit:PrivilegedAccessAggregationWindow"));
    }

    [Fact]
    public async Task Valid_windows_start_the_host()
    {
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Audit:DenialAggregationWindow", "00:00:10");
            b.UseSetting("Audit:PrivilegedAccessAggregationWindow", "01:00:00");
        });

        using var client = factory.CreateClient();
    }
}
