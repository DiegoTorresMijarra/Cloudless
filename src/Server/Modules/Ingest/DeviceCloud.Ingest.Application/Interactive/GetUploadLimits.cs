using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Ingest.Application.Interactive;

public sealed record UploadLimits(long MaxFileBytes, long MaxPatchBytes, int MaxConcurrentPatches, int MaxBatchItems);

/// <summary>The limits an uploading client needs (ingest.md 12.7). Concurrency is counted per Device or per user.</summary>
public sealed class GetUploadLimits(IIngestSettings settings)
{
    public UploadLimits Execute(CurrentPrincipal principal)
    {
        var current = settings.Current;
        return new UploadLimits(current.MaxFileBytes, current.MaxPatchBytes,
            principal.SessionKind == SessionKind.Device ? current.MaxConcurrentPatchesPerDevice : current.MaxConcurrentPatchesPerUser,
            current.InteractiveBatchMaxItems);
    }
}
