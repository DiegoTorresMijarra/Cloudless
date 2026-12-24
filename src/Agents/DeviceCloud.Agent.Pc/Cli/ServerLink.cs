using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;

namespace DeviceCloud.Agent.Pc.Cli;

/// <summary>What the orders ask the server themselves, only while no background process uses the credential.</summary>
internal static class ServerLink
{
    /// <summary>One poll of the Jobs; the state is the owner's one.</summary>
    public static async Task<PollResult> PollJobsAsync(
        CliContext context, StoredCredential credential, IAgentStateStore state, CancellationToken ct)
    {
        using var channel = await OpenAsync(context, credential, ct);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            return await new JobsPoller(
                new BackupProtocolClient(channel), state, context.Services.Time, context.Options.Scheduler, _ => { }).PollAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return PollResult.Unavailable;
        }
    }

    /// <summary>The channel with the stored credential: only for whoever holds the instance lock.</summary>
    public static async Task<DeviceCloudChannel> OpenAsync(CliContext context, StoredCredential credential, CancellationToken ct)
    {
        // The channel keeps using the certificate: it is released with the process.
        var root = await ExtraRootAsync(context, credential, ct);
        return new DeviceCloudChannel(
            new DeviceCloudClientOptions(
                [.. credential.ServerUrls.Select(u => new Uri(u))], context.Options.Product, context.Options.Version,
                context.Options.Platform, context.Options.Architecture, root),
            new CredentialStoreSink(context.Services.Credentials, context.Services.Environment.MachineId), context.Services.Time, _ => { });
    }

    // Only a connection to the port: nothing is sent, so the credential is not touched.
    public static async Task<bool> ReachableAsync(IReadOnlyList<string> servers, CancellationToken ct)
    {
        foreach (var server in servers.Select(s => new Uri(s)))
        {
            using var socket = new TcpClient();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                await socket.ConnectAsync(server.DnsSafeHost, server.Port, limit.Token);
                return true;
            }
            catch (Exception e) when (e is SocketException || (e is OperationCanceledException && !ct.IsCancellationRequested))
            {
            }
        }

        return false;
    }

    // Only the certificate whose fingerprint the credential holds is trusted.
    private static async Task<X509Certificate2?> ExtraRootAsync(CliContext context, StoredCredential credential, CancellationToken ct)
    {
        if (credential.CaCertificateSha256 is not { } expected || context.Services.ReadServerCa is not { } read)
            return null;
        var certificate = X509Certificate2.CreateFromPem(await read(ct));
        if (string.Equals(
            certificate.GetCertHashString(HashAlgorithmName.SHA256),
            expected.Replace(":", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase))
        {
            return certificate;
        }

        certificate.Dispose();
        throw new InvalidDataException("El certificado raíz guardado no es el de la vinculación.");
    }

    /// <summary>What can go wrong reading the saved root certificate.</summary>
    public static bool IsCertificateError(Exception e) =>
        e is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException or ArgumentException;
}
