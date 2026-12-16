#pragma warning disable CS9113 // red-commit skeleton
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Domain;

namespace DeviceCloud.Ingest.Infrastructure;

internal sealed class UploadRepository(IngestDbContext db, IIngestLockHook hook) : IUploadRepository
{
    public Task<Upload?> GetAsync(UploadId id, CancellationToken ct) => Task.FromResult<Upload?>(null);
    public Task<Upload?> LockAsync(UploadId id, CancellationToken ct) => Task.FromResult<Upload?>(null);
    public Task<Upload?> LockByTusResourceAsync(TusResourceId id, CancellationToken ct) => Task.FromResult<Upload?>(null);
    public Task<IReadOnlyList<Upload>> AddManyAsync(IReadOnlyList<Upload> uploads, CancellationToken ct) => Task.FromResult<IReadOnlyList<Upload>>([]);
    public Task UpdateAsync(Upload upload, CancellationToken ct) => Task.CompletedTask;
    public Task<int> ActivateAsync(CorrelationId correlation, QuotaReservationId reservation, DateTimeOffset now, CancellationToken ct) => Task.FromResult(0);
    public Task<long> SumOutstandingStagingBytesAsync(CancellationToken ct) => Task.FromResult(0L);
    public Task<IReadOnlyList<Upload>> ListNonTerminalAsync(CorrelationId correlation, CancellationToken ct) => Task.FromResult<IReadOnlyList<Upload>>([]);
    public Task<DeviceUploadUsage> GetDeviceUsageAsync(DeviceId device, CancellationToken ct) => Task.FromResult(new DeviceUploadUsage(0, 0));
    public Task<DateTimeOffset?> GetLastActivityAsync(CorrelationId correlation, CancellationToken ct) => Task.FromResult<DateTimeOffset?>(null);
    public async IAsyncEnumerable<Upload> ListInactiveAsync(DateTimeOffset lastActivityBefore, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct) { await Task.CompletedTask; yield break; }
    public async IAsyncEnumerable<Upload> ListStalledFinalizationsAsync(DateTimeOffset leaseBefore, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct) { await Task.CompletedTask; yield break; }
    public Task<bool> IsStagingKeyLiveAsync(StagingKey key, CancellationToken ct) => Task.FromResult(false);
}
