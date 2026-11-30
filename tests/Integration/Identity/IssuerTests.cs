using System.Net;
using System.Text.Json;
using Xunit;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>
/// Fixed <c>issuer</c> (decision of the user, 2026-11-30): the first of <c>Identity:PublicUrls</c>. The Host header and the scheme of
/// a request influence neither the metadata nor the validation of the tokens.
/// </summary>
public sealed class IssuerTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Canonical = "https://nube.example.org";
    private const string Lan = "http://192.168.1.10:8080";

    private async Task<OidcTestHost> StartAsync()
    {
        var database = $"issuer_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), publicUrls: [Canonical, Lan]);
    }

    // Escenario: metadatos con el issuer canónico
    [Theory]
    [InlineData(Canonical)]
    [InlineData(Lan)]
    [InlineData("http://otro-host.invalid:9999")]
    [InlineData("https://localhost")]
    public async Task Metadata_announce_the_canonical_issuer_whatever_host_is_asked(string askedAt)
    {
        await using var host = await StartAsync();

        var json = await host.ClientAt(askedAt).GetStringAsync("/.well-known/openid-configuration");

        var document = JsonDocument.Parse(json).RootElement;
        Assert.Equal(Canonical, document.GetProperty("issuer").GetString()!.TrimEnd('/'));
        Assert.StartsWith(Canonical + "/", document.GetProperty("token_endpoint").GetString());
    }

    // Escenario: un token vale por cualquiera de las URL públicas
    [Theory]
    [InlineData(Canonical, Lan)]
    [InlineData(Lan, Canonical)]
    [InlineData(Canonical, "http://otro-host.invalid:9999")]
    public async Task A_token_issued_through_one_public_url_is_valid_through_another(string issuedAt, string usedAt)
    {
        await using var host = await StartAsync();
        var token = await host.MintAsync("pwa", baseAddress: issuedAt);

        var response = await host.GetPrincipalAsync(token, baseAddress: usedAt);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
