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
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;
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
    public required Guid MovilRoot { get; init; }
    public required Guid PcRoot { get; init; }
    public required Guid PersonalSpace { get; init; }
    public required Guid PersonalRoot { get; init; }

    /// <summary>The real Storage with the pause hooks of the finalization (issue 0116).</summary>
    public required StorageHooks Storage { get; init; }
    public required RepositoryHooks Repository { get; init; }
    public required EventLog Events { get; init; }

    private const string LinkGrant = "urn:devicecloud:params:oauth:grant-type:device_link_code";

    private static async Task<(Guid Id, string Token, Guid Root)> LinkAsync(OidcTestHost host, string name)
    {
        var codeResponse = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", null, await LoginAsync(host, "lucia"));
        Assert.Equal(HttpStatusCode.Created, codeResponse.StatusCode);
        var code = (await JsonAsync(codeResponse)).GetProperty("code").GetString()!;
        var response = await host.SecureClient().PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = LinkGrant, ["client_id"] = "devicecloud-agent", ["scope"] = "offline_access dc.api",
            ["link_code"] = code, ["device_name"] = name, ["platform"] = "linux",
        }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        var id = body.GetProperty("device_id").GetGuid();
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var roots = await scope.ServiceProvider.GetRequiredService<DeviceCloud.Storage.Application.Ports.INodeRepository>()
            .ListDeviceRootIdsAsync(new DeviceCloud.Storage.Domain.DeviceId(id), default);
        return (id, body.GetProperty("access_token").GetString()!, roots.Single().Value);
    }

    public static async Task<TusWorld> StartAsync(Identity.IdentityDatabaseFixture fixture, Dictionary<string, string>? extra = null, long? freeBytes = null,
        TimeProvider? clock = null, Action<IServiceCollection>? configure = null)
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
        var storageHooks = new StorageHooks();
        var repositoryHooks = new RepositoryHooks();
        var events = new EventLog();
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true, settings: settings, clock: clock, configureServices: s =>
        {
            s.RemoveAll<IIngestLockHook>();
            s.AddSingleton<IIngestLockHook>(hook);
            var original = s.Last(d => d.ServiceType == typeof(IStorageIngestion));
            s.Replace(ServiceDescriptor.Describe(typeof(IStorageIngestion), sp =>
            {
                var proxy = System.Reflection.DispatchProxy.Create<IStorageIngestion, StorageSpy>();
                var spy = (StorageSpy)(object)proxy;
                spy.Inner = (IStorageIngestion)(original.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, original.ImplementationType!));
                spy.State = storageHooks;
                return proxy;
            }, original.Lifetime));
            var repository = s.Last(d => d.ServiceType == typeof(IUploadRepository));
            s.Replace(ServiceDescriptor.Describe(typeof(IUploadRepository), sp =>
            {
                var proxy = System.Reflection.DispatchProxy.Create<IUploadRepository, UploadRepositorySpy>();
                var spy = (UploadRepositorySpy)(object)proxy;
                spy.Inner = (IUploadRepository)(repository.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, repository.ImplementationType!));
                spy.State = repositoryHooks;
                return proxy;
            }, repository.Lifetime));
            s.AddSingleton<IIngestEventHandler<UploadCommitted>>(events);
            s.AddSingleton<IIngestEventHandler<UploadFailed>>(events);
            s.RemoveAll<IUploadConcurrencyGate>();
            s.AddSingleton<IUploadConcurrencyGate>(gate);
            s.RemoveAll<IUploadStagingStore>();
            s.AddSingleton<IUploadStagingStore>(_ => new FreeSpaceStaging(new LocalDiskUploadStagingStore(root), () => box.Bytes));
            configure?.Invoke(s);
        });
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        Guid personalSpace;
        Guid personalRoot;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var space = await scope.ServiceProvider.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, default);
            personalSpace = space!.Id.Value;
            personalRoot = space.RootNodeId.Value;
        }
        var movil = await LinkAsync(host, "Movil");
        var pc = await LinkAsync(host, "PC");
                return new TusWorld
        {
            Database = database, StagingRoot = root, Hook = hook, Gate = gate, Host = host, Lucia = lucia, Movil = movil.Id, Pc = pc.Id,
            MovilToken = movil.Token, PcToken = pc.Token, MovilRoot = movil.Root, PcRoot = pc.Root, PersonalSpace = personalSpace, PersonalRoot = personalRoot,
            LuciaPwa = await host.MintAsync("pwa", userId: lucia),
            Free = box, Storage = storageHooks, Repository = repositoryHooks, Events = events,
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

    /// <summary>
    /// Registers an upload of <paramref name="size"/> bytes for <paramref name="device"/> (Ready, or Waiting with <c>ready: false</c>) under the
    /// Device's own root with a real quota reservation (unless <paramref name="reserve"/> is false).
    /// </summary>
    public async Task<Registered> RegisterAsync(Guid device, long size, bool ready = true, string? name = null, Guid? baseNode = null,
        string directory = "DCIM", string? sha256 = null, bool reserve = true, string? fileName = null)
    {
        var data = new TusGeneratedData(size);
        var key = name ?? Guid.NewGuid().ToString("N")[..8];
        var file = fileName ?? $"{key}.jpg";
        var correlation = Guid.NewGuid();
        var hash = sha256 ?? (size == 0 ? "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855" : data.Sha256Hex());
        Guid? reservation = null;
        if (ready && reserve && size > 0)
        {
            await using var reserveScope = Host.Factory.Services.CreateAsyncScope();
            var reserved = await reserveScope.ServiceProvider.GetRequiredService<IStorageIngestion>().ReserveQuotaAsync(
                new QuotaReservationRequest("BackupRun", correlation, PersonalSpace, Lucia, size, DateTimeOffset.UtcNow.AddHours(7)), default);
            reservation = Assert.IsType<QuotaReservationResult.Reserved>(reserved).ReservationId;
        }
        var grant = new UploadGrant(key, correlation, device, Lucia, baseNode ?? (device == Pc ? PcRoot : MovilRoot), directory, file, $"/{directory}/{file}",
            hash, size, new DateTimeOffset(2026, 11, 30, 12, 0, 0, 123, TimeSpan.Zero), reservation, reservation is null ? 0 : size);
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

    public async Task<long> RemainingOfAsync(Guid? reservation) =>
        Convert.ToInt64(await ScalarAsync($"SELECT \"RemainingBytes\" FROM storage.quota_reservations WHERE \"Id\" = '{reservation}'"));

    public string ConnectionString => Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]!;

    public async Task<object?> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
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
        await Host.DropDatabaseAsync();
        NpgsqlConnection.ClearAllPools();
        if (Directory.Exists(StagingRoot)) Directory.Delete(StagingRoot, true);
    }
}

/// <summary>Lets a test pause or replace <c>StoreBlobAsync</c> and <c>CommitVersionAsync</c> (the finalization of issue 0116) without touching the rest of the port.</summary>
internal sealed class StorageHooks
{
    public Func<string, Func<Task<BlobStoreResult>>, Task<BlobStoreResult>>? Store { get; set; }
    public Func<CommitVersionRequest, Func<Task<CommitVersionResult>>, Task<CommitVersionResult>>? Commit { get; set; }
    public int Stores;
    public int Commits;
}

internal class StorageSpy : System.Reflection.DispatchProxy
{
    public IStorageIngestion Inner { get; set; } = null!;
    public StorageHooks State { get; set; } = null!;

    protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
    {
        if (method!.Name == nameof(IStorageIngestion.StoreBlobAsync)) return StoreAsync((string)args![0]!, (Stream)args[1]!, (long)args[2]!, (CancellationToken)args[3]!);
        if (method.Name == nameof(IStorageIngestion.CommitVersionAsync)) return CommitAsync((CurrentPrincipal)args![0]!, (CommitVersionRequest)args[1]!, (CancellationToken)args[2]!);
        try { return method.Invoke(Inner, args); }
        catch (System.Reflection.TargetInvocationException e) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException!).Throw(); throw; }
    }

    private Task<BlobStoreResult> StoreAsync(string sha, Stream content, long size, CancellationToken ct)
    {
        Interlocked.Increment(ref State.Stores);
        Task<BlobStoreResult> Real() => Inner.StoreBlobAsync(sha, content, size, ct);
        return State.Store is { } hook ? hook(sha, Real) : Real();
    }

    private Task<CommitVersionResult> CommitAsync(CurrentPrincipal principal, CommitVersionRequest request, CancellationToken ct)
    {
        Interlocked.Increment(ref State.Commits);
        Task<CommitVersionResult> Real() => Inner.CommitVersionAsync(principal, request, ct);
        return State.Commit is { } hook ? hook(request, Real) : Real();
    }
}

/// <summary>The Ingest events published in process.</summary>
internal sealed class EventLog : IIngestEventHandler<UploadCommitted>, IIngestEventHandler<UploadFailed>
{
    private readonly List<IIngestEvent> published = [];
    public IReadOnlyList<IIngestEvent> Published { get { lock (published) return [.. published]; } }
    public Task HandleAsync(UploadCommitted @event, CancellationToken ct) { lock (published) published.Add(@event); return Task.CompletedTask; }
    public Task HandleAsync(UploadFailed @event, CancellationToken ct) { lock (published) published.Add(@event); return Task.CompletedTask; }
}

internal sealed class FreeBox { public long? Bytes { get; set; } }

/// <summary>The real concurrency gate, observed: <see cref="Entered"/> releases one count per PATCH that got in.</summary>
internal sealed class ObservedGate : IUploadConcurrencyGate
{
    private readonly UploadConcurrencyGate _inner = new();
    public SemaphoreSlim Entered { get; } = new(0);

    /// <summary>One count per PATCH whose lease was released: the handler is over.</summary>
    public SemaphoreSlim Left { get; } = new(0);

    public IDisposable? TryEnter(string key, int max)
    {
        var lease = _inner.TryEnter(key, max);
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
    public Task<StagingCapacity> GetCapacityAsync(CancellationToken ct) => inner.GetCapacityAsync(ct);
}

/// <summary>Makes the write that records a complete upload fail (a database error or a crash between the staging write and its registration).</summary>
internal sealed class RepositoryHooks
{
    public volatile bool FailCompletingProgress;

    /// <summary>Makes the next N writes that record a committed upload fail: the crash between the commit of the Version and that of the upload.</summary>
    public int FailCommitRecords;
}

internal class UploadRepositorySpy : System.Reflection.DispatchProxy
{
    public IUploadRepository Inner { get; set; } = null!;
    public RepositoryHooks State { get; set; } = null!;

    protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
    {
        if (State.FailCompletingProgress && method!.Name == nameof(IUploadRepository.UpdateAsync)
            && args![0] is DeviceCloud.Ingest.Domain.Upload upload && upload.State == DeviceCloud.Ingest.Domain.UploadState.Received)
            throw new InvalidOperationException("Injected failure while recording the progress of a complete upload.");
        if (method!.Name == nameof(IUploadRepository.UpdateAsync)
            && args![0] is DeviceCloud.Ingest.Domain.Upload { State: DeviceCloud.Ingest.Domain.UploadState.Committed }
            && Interlocked.Decrement(ref State.FailCommitRecords) >= 0)
            throw new InvalidOperationException("Injected failure while recording a committed upload.");
        try { return method!.Invoke(Inner, args); }
        catch (System.Reflection.TargetInvocationException e) when (e.InnerException is not null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw(); throw; }
    }
}
