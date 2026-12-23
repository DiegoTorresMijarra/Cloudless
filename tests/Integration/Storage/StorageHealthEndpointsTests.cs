using System.Net;
using System.Text.Json;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>Issue 0150 (storage.md 12.7), integration layer (ADR-0017): the Storage part of the health panel over PostgreSQL, FileSystem and HTTP.</summary>
public sealed class StorageHealthEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Endpoint = "/api/admin/health/storage";

    private sealed class Capacity : IBlobStoreCapacityProbe
    {
        public required StorageCapacity? Value { get; init; }
        public Task<StorageCapacity?> GetAsync(CancellationToken ct) => Task.FromResult(Value);
    }

    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required string ConnectionString { get; init; }
        public required string RootPwa { get; init; }
        public required string MartaPwa { get; init; }

        public async Task<object?> ScalarAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
        }
    }

    private async Task<World> StartAsync(IBlobStoreCapacityProbe? probe = null, Dictionary<string, string>? extra = null)
    {
        var database = $"health_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var settings = new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" };
        foreach (var (key, value) in extra ?? []) settings[key] = value;
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true, settings: settings,
            configureServices: probe is null ? null : s => s.AddSingleton(probe));
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        await SeedUserAsync(host, "marta", IdentityRole.Admin);
        return new World
        {
            Host = host, ConnectionString = fixture.ConnectionStringFor(database),
            RootPwa = await LoginAsync(host, "root"), MartaPwa = await LoginAsync(host, "marta"),
        };
    }

    private static async Task<JsonElement> ReadAsync(World w)
    {
        var response = await SendAsync(w.Host, HttpMethod.Get, Endpoint, null, w.RootPwa);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return await JsonAsync(response);
    }

    private static JsonElement Kind(JsonElement body, string kind) =>
        Assert.Single(body.GetProperty("maintenance").EnumerateArray(), m => m.GetProperty("kind").GetString() == kind);

    // Escenarios: espacio libre del almacen FileSystem; un trabajo de mantenimiento fallido aparece con su ultima ejecucion
    [Fact]
    public async Task The_superadmin_reads_the_capacity_of_the_FileSystem_store_and_the_last_run_of_each_maintenance_job()
    {
        await using var w = await StartAsync();
        var startedAt = DateTimeOffset.UtcNow.AddMinutes(1);
        await using (var scope = w.Host.Factory.Services.CreateAsyncScope())
        {
            var runs = scope.ServiceProvider.GetRequiredService<IMaintenanceRunRepository>();
            var run = await runs.StartAsync(MaintenanceKind.Retention, startedAt, default);
            await runs.CompleteAsync(run.Id, MaintenanceStatus.Failed, new Dictionary<string, long>(), "boom", startedAt.AddSeconds(5), default);
        }

        var body = await ReadAsync(w);

        var store = body.GetProperty("blobStore");
        Assert.Equal("FileSystem", store.GetProperty("provider").GetString());
        Assert.True(store.GetProperty("totalBytes").GetInt64() > 0);
        Assert.InRange(store.GetProperty("freeBytes").GetInt64(), 0, store.GetProperty("totalBytes").GetInt64());
        Assert.Equal(7, body.GetProperty("maintenance").GetArrayLength());
        var retention = Kind(body, "retention");
        Assert.Equal("Failed", retention.GetProperty("lastRun").GetProperty("status").GetString());
        Assert.True((retention.GetProperty("lastRun").GetProperty("startedAt").GetDateTimeOffset() - startedAt).Duration() < TimeSpan.FromSeconds(1));
        Assert.False(retention.GetProperty("running").GetBoolean());
        Assert.Equal(0, body.GetProperty("thumbnails").GetProperty("pending").GetInt64());
        Assert.Equal(0, body.GetProperty("thumbnails").GetProperty("failed").GetInt64());
    }

    // Escenarios: aviso por poco espacio libre; un almacen que no informa su capacidad no la lleva
    [Fact]
    public async Task The_store_warns_below_the_configured_percentage_of_free_space()
    {
        await using var w = await StartAsync(new Capacity { Value = new StorageCapacity(1000, 50) },
            new Dictionary<string, string> { ["Storage:Health:FreeSpaceWarnPercent"] = "10" });

        var store = (await ReadAsync(w)).GetProperty("blobStore");

        Assert.True(store.GetProperty("warn").GetBoolean());
        Assert.Equal(1000, store.GetProperty("totalBytes").GetInt64());
        Assert.Equal(50, store.GetProperty("freeBytes").GetInt64());
    }

    [Fact]
    public async Task A_store_without_capacity_answers_without_totalBytes_nor_freeBytes()
    {
        await using var w = await StartAsync(new Capacity { Value = null });

        var store = (await ReadAsync(w)).GetProperty("blobStore");

        Assert.Equal("FileSystem", store.GetProperty("provider").GetString());
        Assert.False(store.TryGetProperty("totalBytes", out _));
        Assert.False(store.TryGetProperty("freeBytes", out _));
        Assert.False(store.GetProperty("warn").GetBoolean());
    }

    // Escenario: un admin no lee los paneles
    [Fact]
    public async Task An_admin_gets_403_superadmin_required_and_the_denial_is_audited()
    {
        await using var w = await StartAsync();

        var response = await SendAsync(w.Host, HttpMethod.Get, Endpoint, null, w.MartaPwa);

        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{response.StatusCode} {text}");
        Assert.Equal("superadmin_required", JsonDocument.Parse(text).RootElement.GetProperty("code").GetString());
        Assert.Equal(1L, await w.ScalarAsync($"SELECT count(*) FROM audit.audit_entries WHERE \"Action\" = '{StorageAuditActions.AccessDenied}' AND \"Outcome\" = 'Denied' AND \"Details\"->'data'->>'operation' = 'health.get' AND \"Details\"->'data'->>'error' = 'superadmin_required'"));
    }
}
