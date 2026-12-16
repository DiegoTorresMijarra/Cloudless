using DeviceCloud.Ingest.Application.Tus;

namespace DeviceCloud.Upload;

/// <summary>A use case refused the tus request: the wrapper middleware turns it into the documented status and code.</summary>
internal sealed class TusRequestException(TusFailure failure) : Exception(failure.Code ?? "tus_conflict")
{
    public TusFailure Failure { get; } = failure;
}
