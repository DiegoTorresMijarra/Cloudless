using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Client;

namespace DeviceCloud.Agent.Pc.Core.Background;

/// <summary>The credential of the channel, kept in the credential store of this machine. One of another machine is never handed out.</summary>
public sealed class CredentialStoreSink(ICredentialStore store, string machineId) : ICredentialSink
{
    public async Task<DeviceCredential?> LoadAsync(CancellationToken ct) =>
        await store.LoadAsync(ct) is { } stored && stored.MachineId == machineId
            ? new DeviceCredential(stored.RefreshToken, stored.DeviceId, stored.IssuedAt)
            : null;

    public async Task PersistRotatedAsync(DeviceCredential credential, CancellationToken ct)
    {
        var stored = await store.LoadAsync(ct) ?? throw new InvalidOperationException("The credential was removed while it was refreshed.");
        await store.SaveAsync(
            stored with { RefreshToken = credential.RefreshToken, DeviceId = credential.DeviceId, IssuedAt = credential.IssuedAt }, ct);
    }

    public Task ClearAsync(CancellationToken ct) => store.DeleteAsync(ct);
}
