namespace S3.TusSim;

public sealed record TusSimOptions(
    Uri Server,
    int ChunkBytes = 8 * 1024 * 1024,
    long CutEveryBytes = 0,
    long? TamperAtOffset = null,
    int MaxRetriesPerFile = 50,
    TimeSpan? RetryDelay = null);

public sealed record UploadMetrics(
    int Files, int FilesCompleted, int FilesRejected, int Cuts, int Resumptions,
    long FileBytes, long BytesOnWire, long BytesRetransmitted, TimeSpan Elapsed)
{
    public double ThroughputMiBPerSecond => Elapsed.TotalSeconds <= 0 ? 0 : FileBytes / 1048576.0 / Elapsed.TotalSeconds;
}

public sealed class TusSimClient(HttpClient http, TusSimOptions options)
{
    internal HttpClient Http { get; } = http;
    internal TusSimOptions Options { get; } = options;

    public Task<UploadMetrics> UploadDirectoryAsync(string directory, CancellationToken ct = default) =>
        Task.FromResult(new UploadMetrics(0, 0, 0, 0, 0, 0, 0, 0, TimeSpan.Zero));
}
