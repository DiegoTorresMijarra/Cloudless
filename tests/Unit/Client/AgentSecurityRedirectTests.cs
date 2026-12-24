using System.Net;
using System.Net.Sockets;
using System.Text;
using DeviceCloud.Client.Http;
using Xunit;

namespace DeviceCloud.Unit.Tests.Client;

/// <summary>Issue 0215: a redirect of the server never takes the credential to another host. Real sockets and transport.</summary>
public sealed class AgentSecurityRedirectTests
{
    private const string Secret = "w31-refresh-token-canary";

    [Theory]
    [InlineData(302)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task A_redirect_is_not_followed_so_no_secret_reaches_the_other_host(int status)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var other = Listen(out var elsewhere);
        using var server = Listen(out var origin);
        var served = AnswerAsync(server, $"HTTP/1.1 {status} Moved\r\nLocation: {elsewhere}connect/token\r\n", deadline.Token);
        using var http = new HttpClient(Transport.Create([origin], extraRoot: null));
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(origin, "connect/token"))
        {
            Content = new FormUrlEncodedContent([new("refresh_token", Secret)]),
        };

        using var response = await http.SendAsync(request, deadline.Token);

        Assert.Equal(status, (int)response.StatusCode);
        // Positive control: the secret was really sent to the configured server.
        Assert.Contains(Secret, await served, StringComparison.Ordinal);
        Assert.False(other.Pending());
    }

    private static TcpListener Listen(out Uri address)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        address = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");
        return listener;
    }

    private static async Task<string> AnswerAsync(TcpListener listener, string head, CancellationToken ct)
    {
        using var client = await listener.AcceptTcpClientAsync(ct);
        var stream = client.GetStream();
        var buffer = new byte[8192];
        var received = new StringBuilder();
        while (!received.ToString().Contains(Secret, StringComparison.Ordinal))
        {
            var read = await stream.ReadAsync(buffer, ct);
            if (read == 0)
                break;
            received.Append(Encoding.ASCII.GetString(buffer, 0, read));
        }

        await stream.WriteAsync(Encoding.ASCII.GetBytes(head + "Content-Length: 0\r\nConnection: close\r\n\r\n"), ct);
        return received.ToString();
    }
}
