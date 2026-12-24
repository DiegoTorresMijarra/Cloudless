using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DeviceCloud.Client.Http;
using Xunit;

namespace DeviceCloud.Unit.Tests.Client;

/// <summary>Issue 0215: a server with a certificate that is not accepted receives nothing of the request.</summary>
public sealed class AgentSecurityTlsTests
{
    private const string Secret = "tls-secret-7f3a";

    [Theory]
    [InlineData("ours", "localhost", true)]
    [InlineData("other", "localhost", false)]
    [InlineData("ours", "elsewhere.example", false)]
    public async Task The_token_reaches_only_a_certificate_of_the_given_CA_with_the_name_of_the_server(
        string issuer, string name, bool accepted)
    {
        using var ours = Authority("ours");
        using var other = Authority("other");
        using var certificate = Leaf(issuer == "ours" ? ours : other, name);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var address = new Uri($"https://localhost:{((IPEndPoint)listener.LocalEndpoint).Port}");
        var received = ServeAsync(listener, certificate);

        using var handler = Transport.Create([address], ours);
        handler.UseProxy = false;
        using var http = new HttpClient(handler);
        var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Add("Authorization", "Bearer " + Secret);
        var failure = await Record.ExceptionAsync(() => http.SendAsync(request));

        var seen = await received.WaitAsync(TimeSpan.FromSeconds(10));
        if (accepted)
        {
            Assert.Null(failure);
            Assert.Contains(Secret, seen, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(HttpRequestError.SecureConnectionError, Assert.IsType<HttpRequestException>(failure).HttpRequestError);
            Assert.Equal("", seen);
        }
    }

    private static async Task<string> ServeAsync(TcpListener listener, X509Certificate2 certificate)
    {
        using var client = await listener.AcceptTcpClientAsync();
        await using var tls = new SslStream(client.GetStream());
        var buffer = new byte[4096];
        try
        {
            await tls.AuthenticateAsServerAsync(certificate);
            var read = await tls.ReadAsync(buffer);
            if (read > 0)
                await tls.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
            return Encoding.ASCII.GetString(buffer, 0, read);
        }
        catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException)
        {
            return "";
        }
    }

    private static X509Certificate2 Authority(string name)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(2));
    }

    private static X509Certificate2 Leaf(X509Certificate2 authority, string name)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(name);
        request.CertificateExtensions.Add(names.Build());
        using var signed = request.Create(
            authority, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), RandomNumberGenerator.GetBytes(8));
        return signed.CopyWithPrivateKey(key);
    }
}
