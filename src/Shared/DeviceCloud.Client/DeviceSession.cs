namespace DeviceCloud.Client;

internal sealed class DeviceSession(ICredentialSink credentials) : IDeviceSession, IAccessTokenInvalidation
{
    public DeviceSessionState State => DeviceSessionState.None;

    public Task<LinkResult> LinkAsync(Uri server, string linkCode, string deviceName, string platform, CancellationToken ct) =>
        Task.FromResult(new LinkResult(Guid.Empty));

    public Task<string> GetAccessTokenAsync(CancellationToken ct) => credentials.LoadAsync(ct).ContinueWith(_ => "", ct);

    public Task UnlinkAsync(bool revoke, CancellationToken ct) => Task.CompletedTask;

    public void Invalidate(string rejected)
    {
    }
}
