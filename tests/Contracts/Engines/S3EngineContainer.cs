using DeviceCloud.Adapters.BlobStore.S3;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace DeviceCloud.Contract.Tests.Engines;

/// <summary>An S3 engine of ADR-0005 and how to run it. Images are those of <c>deploy/docker-compose.yml</c>. Shared (by link) with the S1 harness.</summary>
public sealed record S3EngineSpec(string Name, S3EngineProfile Profile, string Image, string[] Command, IReadOnlyDictionary<string, string> Environment)
{
    public const string AccessKey = "devicecloud-access";
    public const string SecretKey = "devicecloud-secret-key-0123456789";
    public const int Port = 9000;
    public const string DataPath = "/data";

    public static S3EngineSpec SeaweedFs { get; } = new(
        "seaweedfs",
        S3EngineProfile.SeaweedFs,
        "chrislusf/seaweedfs@sha256:7ca46aeae2f223b37e5d91593c17ab37738eec6df6ab69b48a0487f7643342b9",
        ["server", "-dir=/data", "-s3", "-s3.port=9000", "-ip.bind=0.0.0.0"],
        new Dictionary<string, string> { ["AWS_ACCESS_KEY_ID"] = AccessKey, ["AWS_SECRET_ACCESS_KEY"] = SecretKey });

    public static S3EngineSpec RustFs { get; } = new(
        "rustfs",
        S3EngineProfile.RustFs,
        "rustfs/rustfs@sha256:ee717072290bec9b11abfc0365f8310b00df1cd9b3639943edae47bdef05044a",
        [],
        new Dictionary<string, string>
        {
            ["RUSTFS_ACCESS_KEY"] = AccessKey,
            ["RUSTFS_SECRET_KEY"] = SecretKey,
            ["RUSTFS_ADDRESS"] = ":9000",
            ["RUSTFS_VOLUMES"] = DataPath,
        });

    public static IReadOnlyList<S3EngineSpec> All { get; } = [SeaweedFs, RustFs];

    public static S3EngineSpec ByName(string name) =>
        All.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException($"Unknown engine '{name}'. Known: {string.Join(", ", All.Select(e => e.Name))}.", nameof(name));
}

/// <summary>A running (or restartable) container of an <see cref="S3EngineSpec"/>, started with Testcontainers.</summary>
public sealed class S3EngineContainer : IAsyncDisposable
{
    private readonly IContainer _container;
    private readonly string? _volume;

    private S3EngineContainer(S3EngineSpec spec, IContainer container, string? volume)
    {
        Spec = spec;
        _container = container;
        _volume = volume;
    }

    public S3EngineSpec Spec { get; }

    public string ContainerId => _container.Id;

    public string Endpoint => $"http://{_container.Hostname}:{_container.GetMappedPublicPort(S3EngineSpec.Port)}";

    /// <summary>Creates and starts the container, then waits until the S3 API answers. Throws <see cref="EngineStartException"/> on failure.</summary>
    /// <param name="volume">Named Docker volume for the data directory (kept across kill and restart); null for an anonymous one.</param>
    public static async Task<S3EngineContainer> StartAsync(S3EngineSpec spec, string? volume = null, TimeSpan? readyTimeout = null, CancellationToken ct = default)
    {
        var builder = new ContainerBuilder(spec.Image)
            .WithPortBinding(S3EngineSpec.Port, true)
            .WithEnvironment(spec.Environment);
        if (spec.Command.Length > 0)
            builder = builder.WithCommand(spec.Command);
        if (volume is not null)
            builder = builder.WithVolumeMount(volume, S3EngineSpec.DataPath);

        var engine = new S3EngineContainer(spec, builder.Build(), volume);
        try
        {
            await engine._container.StartAsync(ct);
            await engine.WaitReadyAsync(readyTimeout ?? TimeSpan.FromSeconds(90), ct);
            return engine;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await engine.DisposeAsync();
            throw new EngineStartException(spec, e);
        }
    }

    /// <summary>Restarts a killed container (same data volume) and waits for the S3 API again.</summary>
    public async Task RestartAsync(TimeSpan? readyTimeout = null, CancellationToken ct = default)
    {
        await _container.StartAsync(ct);
        await WaitReadyAsync(readyTimeout ?? TimeSpan.FromSeconds(90), ct);
    }

    public async Task<string> LogsAsync()
    {
        var (stdout, stderr) = await _container.GetLogsAsync();
        return stdout + "\n" + stderr;
    }

    public S3BlobStoreOptions Options(string bucket, int? listPageSize = null) => new()
    {
        Profile = Spec.Profile,
        Endpoint = Endpoint,
        AccessKey = S3EngineSpec.AccessKey,
        SecretKey = S3EngineSpec.SecretKey,
        Bucket = bucket,
        ListPageSize = listPageSize ?? 1000,
    };

    /// <summary>
    /// A store over an empty S3 container: the container is created once and emptied for every call, which isolates a test
    /// from the others. One container per test is not an option: SeaweedFS allocates volumes per S3 container and runs out of
    /// them after a few (finding for issue 0002).
    /// </summary>
    public async Task<S3BlobStore> CreateStoreAsync(string bucket = "devicecloud-contract", CancellationToken ct = default, int? listPageSize = null)
    {
        var store = new S3BlobStore(Options(bucket, listPageSize));
        await store.EnsureBucketAsync(ct);
        await foreach (var hash in store.ListAsync(ct))
            await store.DeleteAsync(hash, ct);
        return store;
    }

    private int _disposed;

    /// <summary>Idempotent: the harness disposes the load engine explicitly (before the power-cut test) and again in a <c>finally</c>.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        // Diagnostics: DEVICECLOUD_ENGINE_LOG_DIR=/some/dir keeps the engine log of every run (stdout and stderr).
        var logDir = Environment.GetEnvironmentVariable("DEVICECLOUD_ENGINE_LOG_DIR");
        if (!string.IsNullOrEmpty(logDir))
        {
            try
            {
                var (stdout, stderr) = await _container.GetLogsAsync();
                Directory.CreateDirectory(logDir);
                await File.WriteAllTextAsync(Path.Combine(logDir, $"{Spec.Name}-{DateTime.UtcNow:HHmmssfff}.log"), stdout + "\n--- stderr ---\n" + stderr);
            }
            catch (Exception)
            {
                // Diagnostics only.
            }
        }

        await _container.DisposeAsync();
        if (_volume is not null)
            await DockerVolume.RemoveAsync(_volume);
    }

    private async Task WaitReadyAsync(TimeSpan timeout, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        Exception? last = null;
        while (!deadline.IsCancellationRequested)
        {
            if (_container.State == TestcontainersStates.Exited)
            {
                var (_, exitedLogs) = await _container.GetLogsAsync(ct: CancellationToken.None);
                throw new InvalidOperationException($"The container of {Spec.Name} exited before its S3 API was ready. Logs: {Tail(exitedLogs)}");
            }

            try
            {
                using var probe = new S3BlobStore(Options("probe"));
                await probe.EnsureBucketAsync(deadline.Token);
                // Listing buckets is not enough: SeaweedFS answers the S3 API before its volume server has registered,
                // and the first writes fail with a 500. "Ready" means that a write and a read work.
                var content = "readiness probe"u8.ToArray();
                var hash = Support.GeneratedContent.HashOf(content);
                await probe.PutAsync(hash, new MemoryStream(content), content.Length, deadline.Token);
                await (await probe.OpenReadAsync(hash, null, deadline.Token)).DisposeAsync();
                await probe.DeleteAsync(hash, deadline.Token);
                return;
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                last = e;
                try { await Task.Delay(500, deadline.Token); } catch (OperationCanceledException) { }
            }
        }

        ct.ThrowIfCancellationRequested();
        var (_, logs) = await _container.GetLogsAsync(ct: CancellationToken.None);
        throw new TimeoutException($"The S3 API of {Spec.Name} did not answer within {timeout.TotalSeconds:0} s. Last error: {last?.Message}. Logs: {Tail(logs)}");
    }

    private static string Tail(string text) => text.Length <= 600 ? text : text[^600..];
}

/// <summary>The engine did not start or its S3 API never became ready: the engine is "not evaluated" (issue 0001).</summary>
public sealed class EngineStartException(S3EngineSpec spec, Exception inner)
    : Exception($"The engine {spec.Name} ({spec.Image}) could not be started: {inner.Message}", inner)
{
    public S3EngineSpec Spec { get; } = spec;
}

internal static class DockerVolume
{
    public static async Task RemoveAsync(string name)
    {
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("docker", ["volume", "rm", "-f", name])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (process is not null)
                await process.WaitForExitAsync();
        }
        catch (Exception)
        {
            // Best effort cleanup of a volume the harness created itself.
        }
    }
}
