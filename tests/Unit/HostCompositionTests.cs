using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DeviceCloud.Host.Composition;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace DeviceCloud.Unit.Tests;

/// <summary>
/// Issue 0290: every registration of the Host can be built, with and without a database. Nothing is started, so no
/// connection is opened.
/// </summary>
public sealed class HostCompositionTests : IDisposable
{
    private readonly string certificate = CreateCertificate();

    public void Dispose() => File.Delete(certificate);

    [Theory]
    [InlineData(null)]
    [InlineData("Host=localhost;Port=1;Database=none;Username=none;Password=none")]
    public void The_container_of_the_Host_is_valid(string? connectionString)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.Configuration["ConnectionStrings:DeviceCloud"] = connectionString;
        builder.Configuration["DataProtection:CertificatePath"] = certificate; // the Identity module needs one (ADR-0046)
        builder.Host.UseDefaultServiceProvider(o =>
        {
            o.ValidateOnBuild = true;
            o.ValidateScopes = true;
        });
        builder.AddDeviceCloudModules();

        var failure = Record.Exception(() => builder.Build());

        Assert.True(failure is null, failure is AggregateException all
            ? string.Join(Environment.NewLine, all.InnerExceptions.Select(e => e.InnerException?.Message ?? e.Message).Distinct())
            : failure?.Message);
    }

    private static string CreateCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=DeviceCloud Data Protection", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var path = Path.Combine(Path.GetTempPath(), $"dc-composition-{Guid.NewGuid():N}.pfx");
        File.WriteAllBytes(path, cert.Export(X509ContentType.Pfx));
        return path;
    }
}
