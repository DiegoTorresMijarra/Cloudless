using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Jobs.Maintenance;

/// <summary>
/// The continuous job <c>ProcessThumbnails</c> (storage.md 6.13, issue 0066): <c>Thumbnails.Concurrency</c> loops that take one task at a time and, when there is
/// nothing due, wait <c>Maintenance.ProcessThumbnailsPollInterval</c>. It does not take the maintenance lock: the claim (<c>FOR UPDATE SKIP LOCKED</c>) and the
/// lease of the task already keep two workers, in this process or in another, from working on the same Blob. A failed pass is logged and never stops the loop.
/// </summary>
public sealed class ThumbnailWorkerService(IServiceScopeFactory scopes, IStorageSettings settings, TimeProvider time, ILogger<ThumbnailWorkerService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var loops = Math.Max(1, settings.Current.Thumbnails.Concurrency);
        await Task.WhenAll(Enumerable.Range(0, loops).Select(_ => LoopAsync(stoppingToken)));
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var idle = true;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var outcome = await scope.ServiceProvider.GetRequiredService<ProcessThumbnails>().RunOnceAsync(ct);
                idle = outcome == ThumbnailRunOutcome.Idle;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                logger.LogError(e, "A thumbnail pass failed; the task keeps its lease and is taken again when it expires.");
            }

            if (!idle)
                continue;
            try
            {
                await Task.Delay(settings.Current.Maintenance.ProcessThumbnailsPollInterval, time, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
