using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace S2.McpServer;

/// <summary>Metadata published by a client at the URL it uses as client_id.</summary>
public sealed record ClientMetadata(string ClientId, string? ClientName, IReadOnlyList<string> RedirectUris);

public sealed class ClientMetadataRejectedException(string reason) : Exception(reason);

public interface IClientMetadataFetcher
{
    Task<ClientMetadata> FetchAsync(Uri url, CancellationToken cancellationToken);
}

/// <summary>
/// Downloads a Client ID Metadata Document. The URL is chosen by whoever starts an authorization
/// request (unauthenticated), so this is an SSRF surface: HTTPS only, public addresses only
/// (checked again on the address actually connected to), no redirects, no proxy, small and fast.
/// </summary>
public sealed class HttpClientMetadataFetcher : IClientMetadataFetcher
{
    private const int MaxBytes = 16 * 1024;

    public async Task<ClientMetadata> FetchAsync(Uri url, CancellationToken cancellationToken)
    {
        if (url.Scheme != Uri.UriSchemeHttps)
        {
            throw new ClientMetadataRejectedException("refused: only https URLs are fetched");
        }

        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ConnectCallback = async (context, token) =>
            {
                var addresses = await PublicAddressesAsync(context.DnsEndPoint.Host, token);
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, token);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        using var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(5),
            MaxResponseContentBufferSize = MaxBytes,
        };

        // Fails before opening any connection; the callback above repeats it against DNS rebinding.
        await PublicAddressesAsync(url.IdnHost, cancellationToken);
        try
        {
            var bytes = await client.GetByteArrayAsync(url, cancellationToken);
            return Parse(bytes);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or InvalidOperationException
            || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new ClientMetadataRejectedException($"the document could not be read: {exception.Message}");
        }
    }

    private static ClientMetadata Parse(byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        return new ClientMetadata(
            root.TryGetProperty("client_id", out var id) ? id.GetString() ?? "" : "",
            root.TryGetProperty("client_name", out var name) ? name.GetString() : null,
            root.TryGetProperty("redirect_uris", out var uris)
                ? uris.EnumerateArray().Select(uri => uri.GetString() ?? "").ToArray()
                : []);
    }

    private static async Task<IPAddress[]> PublicAddressesAsync(string host, CancellationToken cancellationToken)
    {
        IPAddress[] addresses;
        try
        {
            addresses = IPAddress.TryParse(host.Trim('[', ']'), out var literal)
                ? [literal]
                : await Dns.GetHostAddressesAsync(host, cancellationToken);
        }
        catch (SocketException)
        {
            throw new ClientMetadataRejectedException("refused: the host does not resolve");
        }

        return addresses.Length > 0 && addresses.All(IsPublic)
            ? addresses
            : throw new ClientMetadataRejectedException("refused: the host is not a public address");
    }

    private static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return !(b[0] is 0 or 10 or 127 || b[0] >= 224
                || (b[0] == 100 && b[1] is >= 64 and < 128)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 172 && b[1] is >= 16 and < 32)
                || (b[0] == 192 && b[1] is 0 or 168)
                || (b[0] == 198 && b[1] is 18 or 19));
        }

        // Global unicast (2000::/3) without Teredo, documentation and 6to4, which can embed IPv4 addresses.
        return (b[0] & 0xE0) == 0x20
            && !(b[0] == 0x20 && b[1] == 0x02)
            && !(b[0] == 0x20 && b[1] == 0x01 && (b[2] == 0x00 && b[3] == 0x00 || b[2] == 0x0d && b[3] == 0xb8));
    }
}
