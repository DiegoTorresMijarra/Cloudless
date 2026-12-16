using System.Globalization;
using System.Net;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Ingest.Application;
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Application.Tus;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Ingest.Infrastructure;
using DeviceCloud.Ingest.Infrastructure.Staging;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Tests.Tus;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Ingest.Tus;

/// <summary>A Host over PostgreSQL and a disk staging with lucia, two Devices ("Movil" and "PC") and a Pwa Session (issue 0115).</summary>
internal sealed class TusWorld : IAsyncDisposable
{
    public required OidcTestHost Host { get; init; }
    public required string Database { get; init; }
    public required string StagingRoot { get; init; }
    public required Guid Lucia { get; init; }
    public required Guid Movil { get; init; }
    public required Guid Pc { get; init; }
    public required string MovilToken { get; init; }
    public required string PcToken { get; init; }
    public required string LuciaPwa { get; init; }
    public required ScriptedIngestLockHook Hook { get; init; }
    public required ObservedGate Gate { get; init; }
    public required FreeBox Free { get; init; }

    public static async Task<TusWorld> StartAsync(Identity.IdentityDatabaseFixture fixture, Dictionary<string, string>? extra = null, long? freeBytes = null)
    {
        var database = $"tus_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var root = Path.Combine(Path.GetTempPath(), "devicecloud-tus-it", Guid.NewGuid().ToString("N"));
        var hook = new ScriptedIngestLockHook();
        var gate = new ObservedGate();
        var settings = new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000", ["Ingest:Staging:RootPath"] = root };
        foreach (var (k, v) in extra ?? []) settings[k] = v;
        var box = new FreeBox { Bytes = freeBytes };
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true, settings: settings, configureServices: s =>
        {
            s.RemoveAll<IIngestLockHook>();
            s.AddSingleton<IIngestLockHook>(hook);
            s.RemoveAll<IUploadConcurrencyGate>();
            s.AddSingleton<IUploadConcurrencyGate>(gate);
            s.RemoveAll<IUploadStagingStore>();
            s.AddSingleton<IUploadStagingStore>(_ => new FreeSpaceStaging(new LocalDiskUploadStagingStore(root), () => box.Bytes));
        });
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        var movil = Guid.NewGuid();
        var pc = Guid.NewGuid();
        return new TusWorld
        {
            Database = database, StagingRoot = root, Hook = hook, Gate = gate, Host = host, Lucia = lucia, Movil = movil, Pc = pc,
            MovilToken = await host.MintAsync("device", userId: lucia, deviceId: movil),
            PcToken = await host.MintAsync("device", userId: lucia, deviceId: pc),
            LuciaPwa = await host.MintAsync("pwa", userId: lucia),
            Free = box,
        };
    }

    public TusTestClient Client(string token, string? protocol = "1")
    {
        var http = Host.SecureClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", token);
        if (protocol is not null) http.DefaultRequestHeaders.TryAddWithoutValidation("DeviceCloud-Protocol", protocol);
        return new TusTestClient(http);
    }

    public sealed record Registered(string UploadId, UploadGrant Grant, TusGeneratedData Data);

    /// <summary>Registers an upload of <paramref name="size"/> bytes for <paramref name="device"/> (Ready, or Waiting with <c>ready: false</c>).</summary>
    public async Task<Registered> RegisterAsync(Guid device, long size, bool ready = true, string? name = null)
    {
        var data = new TusGeneratedData(size);
        var key = name ?? Guid.NewGuid().ToString("N")[..8];
        var grant = new UploadGrant(key, Guid.NewGuid(), device, Lucia, Guid.NewGuid(), "DCIM", $"{key}.jpg", $"/DCIM/{key}.JPG",
            size == 0 ? new string('e', 64) : data.Sha256Hex(), size, new DateTimeOffset(2026, 11, 30, 12, 0, 0, 123, TimeSpan.Zero), ready ? Guid.NewGuid() : null, 0);
        await using var scope = Host.Factory.Services.CreateAsyncScope();
        var registered = await scope.ServiceProvider.GetRequiredService<IIngestUploads>().RegisterAsync([grant], ready, default);
        return new Registered(registered.Single().UploadId, grant, data);
    }

    public static Dictionary<string, string> Metadata(Registered r) => new()
    {
        ["uploadId"] = r.UploadId,
        ["runId"] = r.Grant.CorrelationId.ToString(),
        ["nodePath"] = r.Grant.NodePath,
        ["sha256"] = "sha256:" + r.Grant.Sha256,
        ["size"] = r.Grant.Size.ToString(CultureInfo.InvariantCulture),
        ["mtime"] = r.Grant.SourceMTime.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
    };

    public async Task<(Uri Location, Registered Upload)> CreateAsync(TusTestClient client, Guid device, long size)
    {
        var upload = await RegisterAsync(device, size);
        using var response = await client.CreateAsync("/uploads", size, Metadata(upload));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (new Uri(client.Http.BaseAddress!, response.Headers.Location!), upload);
    }

    public async Task<string> StateAsync(string uploadId) =>
        (await ScalarAsync($"SELECT \"State\" FROM ingest.uploads WHERE \"Id\" = '{uploadId}'"))!.ToString()!;

    public async Task<long> OffsetOfAsync(string uploadId) =>
        Convert.ToInt64(await ScalarAsync($"SELECT \"Offset\" FROM ingest.uploads WHERE \"Id\" = '{uploadId}'"));

    public async Task<object?> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    public async Task<List<(string Action, string Details)>> AuditAsync()
    {
        await using var scope = Host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync();
        return entries.Select(e => (e.Action, e.DetailsJson)).ToList();
    }

    public async Task WaitForBlockedBackendAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (Convert.ToInt64(await ScalarAsync("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'")) == 0)
        {
            timeout.Token.ThrowIfCancellationRequested();
            await Task.Delay(20); // polls pg_stat_activity: the condition is the server's
        }
    }

    public static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await JsonAsync(response)).GetProperty("code").GetString());
    }

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        if (Directory.Exists(StagingRoot)) Directory.Delete(StagingRoot, true);
    }
}

internal sealed class FreeBox { public long? Bytes { get; set; } }

/// <summary>The real concurrency gate, observed: <see cref="Entered"/> releases one count per PATCH that got in.</summary>
internal sealed class ObservedGate : IUploadConcurrencyGate
{
    private readonly UploadConcurrencyGate _inner = new();
    public SemaphoreSlim Entered { get; } = new(0);

    /// <summary>One count per PATCH whose lease was released: the handler is over.</summary>
    public SemaphoreSlim Left { get; } = new(0);

    public IDisposable? TryEnter(Guid deviceId, int max)
    {
        var lease = _inner.TryEnter(deviceId, max);
        if (lease is null) return null;
        Entered.Release();
        return new Observed(lease, Left);
    }

    private sealed class Observed(IDisposable lease, SemaphoreSlim left) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            lease.Dispose();
            left.Release();
        }
    }
}

/// <summary>The real disk staging, with the free space the test decides (null: the real one).</summary>
internal sealed class FreeSpaceStaging(IUploadStagingStore inner, Func<long?> free) : IUploadStagingStore
{
    public Task CreateAsync(string key, CancellationToken ct) => inner.CreateAsync(key, ct);
    public Task<long> GetLengthAsync(string key, CancellationToken ct) => inner.GetLengthAsync(key, ct);
    public Task<long> AppendAsync(string key, long expectedOffset, Stream data, long maxBytes, CancellationToken ct) => inner.AppendAsync(key, expectedOffset, data, maxBytes, ct);
    public Task<Stream> OpenReadAsync(string key, CancellationToken ct) => inner.OpenReadAsync(key, ct);
    public Task DeleteAsync(string key, CancellationToken ct) => inner.DeleteAsync(key, ct);
    public Task<IReadOnlyList<StagingEntryInfo>> ListAsync(CancellationToken ct) => inner.ListAsync(ct);
    public Task<long> GetAvailableBytesAsync(CancellationToken ct) => free() is { } f ? Task.FromResult(f) : inner.GetAvailableBytesAsync(ct);
}
