namespace DeviceCloud.Client.Tus;

public sealed class TusUploader(DeviceCloudChannel channel) : ITusUploader
{
    public Task<TusUploadOutcome> UploadAsync(TusUploadRequest request, IUploadSource source, IBandwidthLimiter limiter,
        IProgress<long>? progress, CancellationToken ct)
    {
        _ = channel;
        return Task.FromResult(new TusUploadOutcome(TusUploadResult.Gone));
    }
}
