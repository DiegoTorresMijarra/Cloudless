using DeviceCloud.Contracts.Backup.V1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;
using DeviceCloud.Contracts;

namespace DeviceCloud.Agent.Pc.Core.Commands;

public sealed record LinkRequest(IReadOnlyList<Uri> Servers, string Code, string DeviceName, X509Certificate2? ServerCa);

/// <summary>Exchanges the code for a credential and saves it before anything else (agente-pc.md 7.1).</summary>
public static class DeviceLink
{
    /// <summary>Whether a server address may receive a code: https, or http to this machine, without user or fragment.</summary>
    public static bool IsSafeServer(string text, out Uri server)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out server!))
            return false;
        return (server.Scheme == Uri.UriSchemeHttps || (server.Scheme == Uri.UriSchemeHttp && server.IsLoopback))
            && server.UserInfo.Length == 0 && server.Fragment.Length == 0;
    }

    public static async Task<StoredCredential> LinkAsync(
        BackgroundAgentServices services, BackgroundAgentOptions options, LinkRequest request,
        Func<string, CancellationToken, Task> saveServerCa, CancellationToken ct)
    {
        var sink = new FirstToken();
        using var channel = new DeviceCloudChannel(
            new DeviceCloudClientOptions(
                request.Servers, options.Product, options.Version, options.Platform, options.Architecture, request.ServerCa),
            sink, services.Time, _ => { });
        // One request, never retried: a second one would spend the code.
        var linked = await channel.Session.LinkAsync(request.Servers[0], request.Code, request.DeviceName, options.Platform, ct);

        var credential = new StoredCredential(
            sink.Credential!.RefreshToken, linked.DeviceId, [.. request.Servers.Select(s => s.ToString())],
            request.ServerCa is null ? null : Convert.ToHexStringLower(SHA256.HashData(request.ServerCa.RawData)),
            services.Environment.MachineId, services.Time.GetUtcNow());
        var previousCa = request.ServerCa is null ? null : await ReadPreviousCaAsync(services, ct);
        try
        {
            // The code is spent: from here on a Ctrl+C must not lose the credential.
            if (request.ServerCa is not null)
                await saveServerCa(request.ServerCa.ExportCertificatePem(), CancellationToken.None);
            try
            {
                await services.Credentials.SaveAsync(credential, CancellationToken.None);
            }
            catch when (previousCa is not null)
            {
                await saveServerCa(previousCa, CancellationToken.None);
                throw;
            }
        }
        catch (Exception e)
        {
            throw new CredentialNotSavedException(e);
        }

        return credential;
    }

    /// <summary>What the owner of the state writes after a link; a running background process does it by itself.</summary>
    public static async Task AdoptAsync(
        IAgentStateStore state, StoredCredential credential, string deviceName, string platform, CancellationToken ct)
    {
        await DeviceAdoption.ForgetOtherDeviceAsync(state, credential.DeviceId, _ => { }, ct);
        await state.SetConfigAsync(new Dictionary<string, string?>
        {
            [AgentConfigKeys.DeviceId] = credential.DeviceId.ToString(),
            [AgentConfigKeys.DeviceName] = deviceName,
            [AgentConfigKeys.Platform] = platform,
            [AgentConfigKeys.LinkedAt] = credential.IssuedAt.ToString("O"),
            [AgentConfigKeys.ServerUrls] = JsonSerializer.Serialize(credential.ServerUrls, ProtocolJson.Options),
            [AgentConfigKeys.CredentialState] = null,
        }, ct);
        await state.RemoveStatusNoteAsync("relinkRequired", ct);
    }

    private static async Task<string?> ReadPreviousCaAsync(BackgroundAgentServices services, CancellationToken ct)
    {
        try
        {
            return services.ReadServerCa is { } read ? await read(ct) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed class FirstToken : ICredentialSink
    {
        public DeviceCredential? Credential { get; private set; }

        public Task<DeviceCredential?> LoadAsync(CancellationToken ct) => Task.FromResult(Credential);

        public Task PersistRotatedAsync(DeviceCredential credential, CancellationToken ct)
        {
            Credential = credential;
            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken ct) => Task.CompletedTask;
    }
}

/// <summary>The server linked the device and spent the code, but the credential could not be kept.</summary>
public sealed class CredentialNotSavedException(Exception inner) : Exception(inner.Message, inner);
