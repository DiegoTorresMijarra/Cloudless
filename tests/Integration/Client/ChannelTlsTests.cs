using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DeviceCloud.Client;
using Xunit;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Integration.Tests.Client;

/// <summary>Issue 0187: TLS against an in-process Kestrel with a test CA. No Docker.</summary>
public sealed class ChannelTlsTests
{
    [Fact]
    public async Task A_certificate_of_the_configured_extra_root_is_accepted()
    {
        using var ca = CreateCa("Device Cloud test CA");
        await using var server = await StartAsync(ca, "localhost");
        using var channel = Channel(server.Url, ca);

        var response = await channel.Http.PostAsync("api/devices/me/unlink", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(false, "localhost")]
    [InlineData(true, "localhost")]
    [InlineData(null, "other.example.org")]
    public async Task An_unknown_CA_or_a_wrong_name_fails_the_connection(bool? otherRoot, string certificateName)
    {
        using var ca = CreateCa("Device Cloud test CA");
        using var other = CreateCa("Another CA");
        await using var server = await StartAsync(ca, certificateName);
        using var channel = Channel(server.Url, otherRoot switch { false => null, true => other, null => ca });

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => channel.Http.GetAsync("api/backup/protocol"));

        Assert.Equal(HttpRequestError.SecureConnectionError, error.HttpRequestError);
    }

    private static DeviceCloudChannel Channel(Uri url, X509Certificate2? root) => new(
        new DeviceCloudClientOptions([url], "devicecloud-agent-pc", "1.0.0", "linux", "x64", root), new NoSession());

    private sealed class NoSession : IDeviceSession
    {
        public DeviceSessionState State => DeviceSessionState.Active;
        public Task<string> GetAccessTokenAsync(CancellationToken ct) => Task.FromResult("token");
        public Task<LinkResult> LinkAsync(Uri server, string linkCode, string deviceName, string platform, CancellationToken ct) => throw new NotSupportedException();
        public Task UnlinkAsync(bool revoke, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed record TlsServer(WebApplication App, Uri Url) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => App.DisposeAsync();
    }

    private static async Task<TlsServer> StartAsync(X509Certificate2 ca, string name)
    {
        var certificate = CreateServerCertificate(ca, name);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, o => o.UseHttps(certificate)));
        var app = builder.Build();
        app.Run(context => context.Response.WriteAsync("{}"));
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return new TlsServer(app, new Uri($"https://localhost:{new Uri(address).Port}"));
    }

    private static X509Certificate2 CreateCa(string name)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null);
    }

    private static X509Certificate2 CreateServerCertificate(X509Certificate2 ca, string name)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(name);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var issued = request.Create(ca, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(7), RandomNumberGenerator.GetBytes(16));
        using var withKey = issued.CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null);
    }
}
