using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Client;

namespace DeviceCloud.Agent.Pc.Core.Background;

/// <summary>
/// The credential of the channel, kept in the credential store of this machine. One of another machine is never handed out. It only
/// replaces or removes the one it handed out or saved last: the device may have been linked again in the meantime.
/// </summary>
public sealed class CredentialStoreSink(ICredentialStore store, string machineId) : ICredentialSink
{
    /// <summary>The refresh token last handed out or saved.</summary>
    public string? LastToken { get; private set; }

    public async Task<DeviceCredential?> LoadAsync(CancellationToken ct)
    {
        if (await store.LoadAsync(ct) is not { } stored || stored.MachineId != machineId)
            return null;
        LastToken = stored.RefreshToken;
        return new DeviceCredential(stored.RefreshToken, stored.DeviceId, stored.IssuedAt);
    }

    public async Task PersistRotatedAsync(DeviceCredential credential, CancellationToken ct)
    {
        if (await store.LoadAsync(ct) is not { } stored || stored.RefreshToken != LastToken)
            return;
        await store.SaveAsync(
            stored with { RefreshToken = credential.RefreshToken, DeviceId = credential.DeviceId, IssuedAt = credential.IssuedAt }, ct);
        LastToken = credential.RefreshToken;
    }

    public async Task ClearAsync(CancellationToken ct)
    {
        if ((await store.LoadAsync(ct))?.RefreshToken == LastToken)
            await store.DeleteAsync(ct);
    }
}
