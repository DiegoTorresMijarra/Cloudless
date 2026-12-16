using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Ingest.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>Issue 0118 (skeleton).</summary>
public sealed class UploadResultHandlers(IRunPlanRepository plan, IBackupRunRepository runs, IBackupUnitOfWork unitOfWork, IBackupSettings settings, TimeProvider clock)
    : IIngestEventHandler<UploadCommitted>, IIngestEventHandler<UploadFailed>
{
    private object[] Deps => [plan, runs, unitOfWork, settings, clock];
    public Task HandleAsync(UploadCommitted @event, CancellationToken ct) => Task.CompletedTask;
    public Task HandleAsync(UploadFailed @event, CancellationToken ct) => Task.CompletedTask;
}
