using System.Diagnostics;
using System.Security.Cryptography;
using DeviceCloud.Adapters.BlobStore.S3;
using DeviceCloud.Contract.Tests.Engines;
using DeviceCloud.Contract.Tests.Support;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Domain;

namespace S1.BlobStore.Harness;

public sealed record EngineReport
{
    public required string Engine { get; init; }
    public required string Status { get; init; } // "evaluated" | "not_evaluated"
    public string? Cause { get; init; }
    public ImageInfo? Image { get; init; }
    public double? StartupSeconds { get; init; }
    public StatsSummary? Idle { get; init; }
    public LoadReport? Load { get; init; }
    public IntegrityReport? Integrity { get; init; }
}

public sealed record LoadReport(
    StatsSummary DuringLoad,
    double LargePutMiBps,
    double LargeGetMiBps,
    double SmallPutPerSecond,
    double SmallGetPerSecond,
    double SmallPutMiBps,
    int SmallFailures);

/// <summary>
/// Result of the power-cut test. A failure of the test itself (no restart, unreadable objects) is part of the result and keeps
/// the figures measured before it; counts that could not be measured are null. The engine is "not_evaluated" only when it does
/// not start or fails the smoke check.
/// </summary>
public sealed record IntegrityReport(
    string Method,
    int AcknowledgedBlobs,
    int? AcknowledgedMissingAfterRestart,
    int? CorruptBlobsAfterRestart,
    int? UnacknowledgedPresent,
    bool? LargeBlobVisibleAfterRestart,
    bool? LargeBlobCorrupt,
    double? RestartSeconds,
    string[] Notes,
    bool RestartFailed = false,
    int? UnreadableAfterRestart = null,
    string? Cause = null);

/// <summary>The measurements of issue 0001: startup, idle and load RAM/CPU, throughput and integrity after a simulated power cut.</summary>
public static class Measurements
{
    private const string Bucket = "s1-harness";

    public static async Task<EngineReport> EvaluateAsync(S3EngineSpec spec, HarnessOptions o, CancellationToken ct)
    {
        ImageInfo? image = null;
        try
        {
            image = await Docker.InspectImageAsync(spec.Image);
        }
        catch (Exception)
        {
            // The image may not be local yet; it is inspected again after the start (which pulls it).
        }

        S3EngineContainer engine;
        var startup = Stopwatch.StartNew();
        try
        {
            engine = await S3EngineContainer.StartAsync(spec, ct: ct);
        }
        catch (EngineStartException e)
        {
            return NotEvaluated(spec, image, $"the engine did not start or its S3 API never became ready: {e.InnerException?.Message ?? e.Message}");
        }

        startup.Stop();
        try
        {
            image ??= await Docker.InspectImageAsync(spec.Image);

            using var store = await engine.CreateStoreAsync(Bucket, ct);
            var smoke = await SmokeAsync(store, ct);
            if (smoke is not null)
                return NotEvaluated(spec, image, $"the contract smoke check failed against this engine: {smoke}");

            Console.WriteLine($"[{spec.Name}] idle sampling for {o.IdleSeconds} s ...");
            StatsSummary idle;
            await using (var sampler = new StatsSampler(engine.ContainerId))
            {
                await Task.Delay(TimeSpan.FromSeconds(o.IdleSeconds), ct);
                idle = await sampler.StopAsync();
            }

            Console.WriteLine($"[{spec.Name}] load: {o.LargeMiB} MiB large Blob and {o.SmallCount} x {o.SmallKiB} KiB small Blobs ...");
            var load = await LoadAsync(engine, store, o, ct);

            await engine.DisposeAsync();
            Console.WriteLine($"[{spec.Name}] integrity after a simulated power cut (docker kill -s KILL) ...");
            var integrity = await IntegrityAsync(spec, o, ct);

            return new EngineReport
            {
                Engine = spec.Name,
                Status = "evaluated",
                Image = image,
                StartupSeconds = Math.Round(startup.Elapsed.TotalSeconds, 2),
                Idle = idle,
                Load = load,
                Integrity = integrity,
            };
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return NotEvaluated(spec, image, $"a measurement failed: {e.GetType().Name}: {e.Message}");
        }
        finally
        {
            await engine.DisposeAsync();
        }
    }

    private static EngineReport NotEvaluated(S3EngineSpec spec, ImageInfo? image, string cause) =>
        new() { Engine = spec.Name, Status = "not_evaluated", Cause = cause, Image = image };

    /// <summary>Returns null if put, exists, read, list and delete work; the failure otherwise.</summary>
    private static async Task<string?> SmokeAsync(IBlobStore store, CancellationToken ct)
    {
        try
        {
            var content = "s1 smoke"u8.ToArray();
            var hash = GeneratedContent.HashOf(content);
            await store.PutAsync(hash, new MemoryStream(content), content.Length, ct);
            if (!await store.ExistsAsync(hash, ct))
                return "exists returned false after put";
            await using (var read = await store.OpenReadAsync(hash, null, ct))
            {
                if ((await GeneratedContent.HashAsync(read, ct)).Hash != hash)
                    return "content read differs from content written";
            }

            var listed = new List<BlobHash>();
            await foreach (var h in store.ListAsync(ct))
                listed.Add(h);
            if (!listed.Contains(hash))
                return "list does not return the Blob";
            await store.DeleteAsync(hash, ct);
            return null;
        }
        catch (Exception e)
        {
            return $"{e.GetType().Name}: {e.Message}";
        }
    }

    private static async Task<LoadReport> LoadAsync(S3EngineContainer engine, S3BlobStore store, HarnessOptions o, CancellationToken ct)
    {
        var large = new GeneratedContent(o.LargeMiB * 1024L * 1024, seed: 7);
        var smallBytes = o.SmallKiB * 1024;
        var small = Enumerable.Range(0, o.SmallCount).Select(i =>
        {
            var content = new byte[smallBytes];
            new Random(100_000 + i).NextBytes(content);
            return (Hash: GeneratedContent.HashOf(content), Content: content);
        }).ToArray();
        _ = large.Hash; // computed before the clock starts

        await using var sampler = new StatsSampler(engine.ContainerId);

        var sw = Stopwatch.StartNew();
        await using (var source = large.Open())
            await store.PutAsync(large.Hash, source, large.Size, ct);
        var largePut = o.LargeMiB / sw.Elapsed.TotalSeconds;

        sw.Restart();
        await using (var read = await store.OpenReadAsync(large.Hash, null, ct))
        {
            var (hash, length) = await GeneratedContent.HashAsync(read, ct);
            if (hash != large.Hash || length != large.Size)
                throw new InvalidDataException("the large Blob read back differs from the one written");
        }

        var largeGet = o.LargeMiB / sw.Elapsed.TotalSeconds;

        var failures = 0;
        sw.Restart();
        await Parallel.ForEachAsync(small, new ParallelOptions { MaxDegreeOfParallelism = o.Concurrency, CancellationToken = ct }, async (b, t) =>
        {
            try { await store.PutAsync(b.Hash, new MemoryStream(b.Content), b.Content.Length, t); }
            catch (Exception) { Interlocked.Increment(ref failures); }
        });
        var putSeconds = sw.Elapsed.TotalSeconds;

        sw.Restart();
        await Parallel.ForEachAsync(small, new ParallelOptions { MaxDegreeOfParallelism = o.Concurrency, CancellationToken = ct }, async (b, t) =>
        {
            try
            {
                await using var read = await store.OpenReadAsync(b.Hash, null, t);
                var (hash, _) = await GeneratedContent.HashAsync(read, t);
                if (hash != b.Hash)
                    Interlocked.Increment(ref failures);
            }
            catch (Exception) { Interlocked.Increment(ref failures); }
        });
        var getSeconds = sw.Elapsed.TotalSeconds;

        var during = await sampler.StopAsync();
        return new LoadReport(
            during,
            Math.Round(largePut, 1),
            Math.Round(largeGet, 1),
            Math.Round(o.SmallCount / putSeconds, 1),
            Math.Round(o.SmallCount / getSeconds, 1),
            Math.Round(o.SmallCount * (smallBytes / 1048576.0) / putSeconds, 2),
            failures);
    }

    /// <summary>
    /// Writes while the container is killed with SIGKILL (the closest to a power cut a container allows: no flush, no clean shutdown;
    /// the host page cache survives, so this does not exercise a real power loss, see the notes), restarts it on the same volume and
    /// verifies that every acknowledged Blob is present and every stored object matches its hash.
    /// </summary>
    private static async Task<IntegrityReport> IntegrityAsync(S3EngineSpec spec, HarnessOptions o, CancellationToken ct)
    {
        const string method = "docker kill -s KILL during concurrent writes, restart, verify every object against its hash";
        var notes = new List<string>
        {
            "SIGKILL of the engine process, then restart on the same volume. The host kernel (and its page cache) survives, so a real power loss on the NAS is not covered: repeat 0002 with a hard reset of the machine if the result is close.",
        };
        var acknowledgedCount = 0;
        try
        {
            return await IntegrityCoreAsync(spec, o, method, notes, n => acknowledgedCount = n, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The engine started and passed the smoke check: a failure here is a finding about the engine, not "not evaluated".
            return new IntegrityReport(method, acknowledgedCount, null, null, null, null, null, null, [.. notes], Cause: $"the integrity test failed before the restart: {e.GetType().Name}: {e.Message}");
        }
    }

    private static async Task<IntegrityReport> IntegrityCoreAsync(
        S3EngineSpec spec, HarnessOptions o, string method, List<string> notes, Action<int> reportAcknowledged, CancellationToken ct)
    {
        var volume = $"s1-harness-{spec.Name}-{Guid.NewGuid():N}";
        await using var engine = await S3EngineContainer.StartAsync(spec, volume, ct: ct);
        var store = await engine.CreateStoreAsync(Bucket, ct);

        var acknowledged = new System.Collections.Concurrent.ConcurrentDictionary<BlobHash, byte>();
        var large = new GeneratedContent(o.KillLargeMiB * 1024L * 1024, seed: 99);
        _ = large.Hash;
        using var stopWriters = new CancellationTokenSource();
        var blobBytes = o.KillBlobKiB * 1024;

        var writers = Enumerable.Range(0, 4).Select(w => Task.Run(async () =>
        {
            for (var i = 0; !stopWriters.IsCancellationRequested; i++)
            {
                var content = new byte[blobBytes];
                new Random(w * 1_000_000 + i).NextBytes(content);
                var hash = GeneratedContent.HashOf(content);
                try
                {
                    await store.PutAsync(hash, new MemoryStream(content), content.Length, stopWriters.Token);
                    acknowledged[hash] = 0; // PutAsync returned: the engine acknowledged the write
                }
                catch (Exception)
                {
                    return;
                }
            }
        })).ToList();
        var largeWriter = Task.Run(async () =>
        {
            try
            {
                await using var source = large.Open();
                await store.PutAsync(large.Hash, source, large.Size, stopWriters.Token);
                acknowledged[large.Hash] = 0;
            }
            catch (Exception)
            {
                // Interrupted by the kill: expected.
            }
        });

        await Task.Delay(TimeSpan.FromSeconds(o.KillAfterSeconds), ct);
        var largeAcknowledgedBeforeKill = acknowledged.ContainsKey(large.Hash);
        await Docker.KillAsync(engine.ContainerId);
        await stopWriters.CancelAsync();
        await Task.WhenAll(writers.Append(largeWriter));
        store.Dispose();
        reportAcknowledged(acknowledged.Count);
        if (largeAcknowledgedBeforeKill)
            notes.Add("The large Blob finished before the kill: raise --kill-large-mib or lower --kill-after-seconds to interrupt it.");

        var restart = Stopwatch.StartNew();
        try
        {
            await engine.RestartAsync(ct: ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new IntegrityReport(method, acknowledged.Count, null, null, null, null, null, null, [.. notes],
                RestartFailed: true, Cause: $"the engine did not restart after the kill: {e.Message}");
        }

        restart.Stop();

        var listed = new HashSet<BlobHash>();
        try
        {
            using var after = await engine.CreateStoreAsyncWithoutCleaning(Bucket, ct);
            await foreach (var h in after.ListAsync(ct))
                listed.Add(h);

            var corrupt = 0;
            var unreadable = 0;
            foreach (var hash in listed.Where(h => h != large.Hash))
            {
                try
                {
                    await using var read = await after.OpenReadAsync(hash, null, ct);
                    if ((await GeneratedContent.HashAsync(read, ct)).Hash != hash)
                        corrupt++;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    unreadable++; // listed but not readable: counted, and the check goes on with the next object
                }
            }

            var largeVisible = listed.Contains(large.Hash);
            var largeCorrupt = false;
            if (largeVisible)
            {
                try
                {
                    await using var read = await after.OpenReadAsync(large.Hash, null, ct);
                    var (hash, length) = await GeneratedContent.HashAsync(read, ct);
                    largeCorrupt = hash != large.Hash || length != large.Size;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    largeCorrupt = true;
                    unreadable++;
                    notes.Add($"The large Blob is listed but not readable after the restart: {e.GetType().Name}: {e.Message}");
                }
            }

            return new IntegrityReport(
                method,
                acknowledged.Count,
                acknowledged.Keys.Count(h => !listed.Contains(h)),
                corrupt,
                listed.Count(h => h != large.Hash && !acknowledged.ContainsKey(h)),
                largeVisible,
                largeCorrupt,
                Math.Round(restart.Elapsed.TotalSeconds, 2),
                [.. notes],
                UnreadableAfterRestart: unreadable,
                Cause: unreadable > 0 ? $"{unreadable} listed object(s) were not readable after the restart" : null);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new IntegrityReport(method, acknowledged.Count, null, null, null, null, null, Math.Round(restart.Elapsed.TotalSeconds, 2), [.. notes],
                Cause: $"the engine restarted but the verification failed ({listed.Count} objects listed so far): {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>A store over an existing S3 container, without emptying it.</summary>
    private static async Task<S3BlobStore> CreateStoreAsyncWithoutCleaning(this S3EngineContainer engine, string bucket, CancellationToken ct)
    {
        var store = new S3BlobStore(engine.Options(bucket));
        await store.EnsureBucketAsync(ct);
        return store;
    }
}
