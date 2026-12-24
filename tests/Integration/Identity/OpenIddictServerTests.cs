using System.Net;
using System.Text.Json;
using DeviceCloud.Adapters.Identity.OpenIddict.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using Xunit;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Issue 0022: the authorization server, the validation of access tokens and the Data Protection ring (ADR-0017, integration layer).</summary>
public sealed class OpenIddictServerTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string PwaCallback = "https://nube.example.org/auth/callback";

    private async Task<string> NewDatabaseAsync()
    {
        var database = $"oidc_{Guid.NewGuid():N}";
        await using var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres"));
        await admin.OpenAsync();
        await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
        await create.ExecuteNonQueryAsync();
        return fixture.ConnectionStringFor(database);
    }

    private static string AuthorizeUrl(string? challenge = "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", string? method = "S256",
        string redirectUri = PwaCallback) =>
        "/connect/authorize?response_type=code&client_id=devicecloud-pwa&scope=openid%20offline_access&state=abc&nonce=n1" +
        $"&redirect_uri={Uri.EscapeDataString(redirectUri)}" +
        (challenge is null ? "" : $"&code_challenge={challenge}") +
        (method is null ? "" : $"&code_challenge_method={method}");

    /// <summary>The OAuth error of a response, whether it came in the body or in the query (or fragment) of a redirect.</summary>
    private static async Task<string?> OAuthErrorAsync(HttpResponseMessage response)
    {
        if (response.Headers.Location is { } location)
        {
            var query = System.Web.HttpUtility.ParseQueryString(location.IsAbsoluteUri ? location.Query : "?" + location.OriginalString.Split('?').ElementAtOrDefault(1));
            return query["error"];
        }
        var body = await response.Content.ReadAsStringAsync();
        if (body.StartsWith('{'))
            return JsonDocument.Parse(body).RootElement.GetProperty("error").GetString();
        // OpenIddict renders the authorization endpoint errors as "name:value" lines (no redirect).
        return body.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("error:", StringComparison.Ordinal))?["error:".Length..];
    }

    private static async Task<string> Describe(HttpResponseMessage r) =>
        $"{(int)r.StatusCode} location={r.Headers.Location} body={await r.Content.ReadAsStringAsync()}";

    // Escenario: metadatos publicados
    [Fact]
    public async Task Metadata_announce_the_endpoints_S256_only_and_no_implicit_or_password()
    {
        await using var host = await OidcTestHost.StartAsync(await NewDatabaseAsync(), harness: false);

        var document = JsonDocument.Parse(await host.Client().GetStringAsync("/.well-known/openid-configuration")).RootElement;

        Assert.Equal("/connect/authorize", new Uri(document.GetProperty("authorization_endpoint").GetString()!).AbsolutePath);
        Assert.Equal("/connect/token", new Uri(document.GetProperty("token_endpoint").GetString()!).AbsolutePath);
        Assert.Equal("/connect/revoke", new Uri(document.GetProperty("revocation_endpoint").GetString()!).AbsolutePath);
        Assert.Equal(["S256"], document.GetProperty("code_challenge_methods_supported").EnumerateArray().Select(e => e.GetString()));
        var grants = document.GetProperty("grant_types_supported").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Contains("authorization_code", grants);
        Assert.Contains("refresh_token", grants);
        Assert.DoesNotContain("implicit", grants);
        Assert.DoesNotContain("password", grants);
        Assert.DoesNotContain("client_credentials", grants);
        var responseTypes = document.GetProperty("response_types_supported").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Equal(["code"], responseTypes);
    }

    // Escenario: claves persistentes
    [Fact]
    public async Task Keys_and_issued_tokens_survive_a_restart()
    {
        var connectionString = await NewDatabaseAsync();
        string jwks, token;
        await using (var first = await OidcTestHost.StartAsync(connectionString))
        {
            jwks = await first.JwksAsync();
            token = await first.MintAsync("pwa");
            Assert.Equal(HttpStatusCode.OK, (await first.GetPrincipalAsync(token)).StatusCode);
        }

        await using var restarted = await OidcTestHost.StartAsync(connectionString);

        Assert.Equal(jwks, await restarted.JwksAsync());
        Assert.Equal(HttpStatusCode.OK, (await restarted.GetPrincipalAsync(token)).StatusCode);
    }

    // Escenario: petición sin PKCE
    [Theory]
    [InlineData(null, null)]
    [InlineData("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", "plain")]
    [InlineData(null, "S256")]
    public async Task Authorize_without_S256_PKCE_answers_invalid_request_and_issues_no_code(string? challenge, string? method)
    {
        var connectionString = await NewDatabaseAsync();
        await using var host = await OidcTestHost.StartAsync(connectionString, harness: false);

        var response = await host.Client().GetAsync(AuthorizeUrl(challenge, method));

        Assert.True("invalid_request" == await OAuthErrorAsync(response), await Describe(response));
        Assert.DoesNotContain("code=", response.Headers.Location?.ToString() ?? "");
        await using var scope = host.Factory.Services.CreateAsyncScope();
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>().CountAsync());
    }

    // Escenario: petición con PKCE (control: llega al marcador de posición y no se emite código)
    [Fact]
    public async Task A_valid_authorize_request_reaches_the_login_placeholder_without_issuing_a_code()
    {
        await using var host = await OidcTestHost.StartAsync(await NewDatabaseAsync(), harness: false);

        var response = await host.Client().GetAsync(AuthorizeUrl());

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/login?request=", response.Headers.Location!.OriginalString);
    }

    // Escenario: redirect_uri no registrada
    [Theory]
    [InlineData("https://evil.example.org/auth/callback")]
    [InlineData("https://nube.example.org/auth/callback/")]
    [InlineData("https://nube.example.org/other")]
    public async Task Authorize_with_an_unregistered_redirect_uri_errors_without_redirecting_there(string redirectUri)
    {
        await using var host = await OidcTestHost.StartAsync(await NewDatabaseAsync(), harness: false);

        var response = await host.Client().GetAsync(AuthorizeUrl(redirectUri: redirectUri));

        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden, $"status {(int)response.StatusCode}");
        Assert.Null(response.Headers.Location);
        Assert.True("invalid_request" == await OAuthErrorAsync(response), await Describe(response));
    }

    // Escenario: API sin token o con token inválido
    [Fact]
    public async Task The_protected_endpoint_answers_401_without_bearer()
    {
        await using var host = await OidcTestHost.StartAsync(await NewDatabaseAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.GetPrincipalAsync(null)).StatusCode);
    }

    [Fact]
    public async Task The_protected_endpoint_answers_401_with_a_tampered_or_garbage_bearer()
    {
        await using var host = await OidcTestHost.StartAsync(await NewDatabaseAsync());
        var token = await host.MintAsync("pwa");
        Assert.Equal(HttpStatusCode.OK, (await host.GetPrincipalAsync(token)).StatusCode);
        var tampered = token[..^4] + (token[^4] == 'A' ? 'B' : 'A') + token[^3..];

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.GetPrincipalAsync(tampered)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.GetPrincipalAsync("not-a-token")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.GetPrincipalAsync("dc_xx_not_an_opaque_token")).StatusCode);
    }

    [Fact]
    public async Task The_protected_endpoint_answers_401_with_an_expired_bearer()
    {
        await using var host = await OidcTestHost.StartAsync(await NewDatabaseAsync());
        var token = await host.MintAsync("pwa", lifetimeSeconds: 2);
        Assert.Equal(HttpStatusCode.OK, (await host.GetPrincipalAsync(token)).StatusCode);

        await Task.Delay(TimeSpan.FromSeconds(3.5));

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.GetPrincipalAsync(token)).StatusCode);
    }

    [Fact]
    public async Task A_revoked_token_entry_is_refused_immediately()
    {
        await using var host = await OidcTestHost.StartAsync(await NewDatabaseAsync());
        var token = await host.MintAsync("pwa");
        Assert.Equal(HttpStatusCode.OK, (await host.GetPrincipalAsync(token)).StatusCode);

        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
            var entries = new List<object>();
            await foreach (var entry in tokens.ListAsync()) entries.Add(entry);
            Assert.NotEmpty(entries); // the access token has an entry in oidc_tokens
            foreach (var entry in entries)
                Assert.True(await tokens.TryRevokeAsync(entry));
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.GetPrincipalAsync(token)).StatusCode);
    }

    // Escenario: tipo de Sesión en el principal
    [Theory]
    [InlineData("pwa", "Pwa", "User")]
    [InlineData("device", "Device", "Device")]
    [InlineData("oauth_client", "OAuthClient", "User")]
    public async Task The_principal_carries_the_session_kind_of_dc_kind(string dcKind, string sessionKind, string principalType)
    {
        await using var host = await OidcTestHost.StartAsync(await NewDatabaseAsync());
        var userId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var token = await host.MintAsync(dcKind, userId, dcKind == "device" ? deviceId : null, sessionId, role: "admin");

        var response = await host.GetPrincipalAsync(token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(sessionKind, KindName(body.GetProperty("sessionKind")));
        Assert.Equal(principalType, KindName(body.GetProperty("type")));
        Assert.Equal(userId, body.GetProperty("userId").GetGuid());
        Assert.Equal(dcKind == "device" ? deviceId : userId, body.GetProperty("principalId").GetGuid());
        Assert.Equal(sessionId, body.GetProperty("sessionId").GetGuid());
        Assert.Equal("Admin", KindName(body.GetProperty("role")));
    }

    private static string KindName(JsonElement e) => e.ValueKind == JsonValueKind.String ? e.GetString()! : e.GetInt32().ToString();

    [Theory]
    [InlineData("hacker")]
    [InlineData("")]
    [InlineData(null)]
    public async Task An_unknown_or_missing_dc_kind_answers_401(string? dcKind)
    {
        await using var host = await OidcTestHost.StartAsync(await NewDatabaseAsync());
        var token = await host.MintAsync(dcKind);

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.GetPrincipalAsync(token)).StatusCode);
    }

    // Revisión final de E1 (hallazgo 3): la validación de la Sesión en cada access token no falla en abierto.
    [Theory]
    [InlineData("pwa")]
    [InlineData("oauth_client")]
    public async Task An_access_token_without_dc_stamp_answers_401(string dcKind)
    {
        await using var host = await OidcTestHost.StartAsync(await NewDatabaseAsync());
        var token = await host.MintAsync(dcKind, withStamp: false);

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.GetPrincipalAsync(token)).StatusCode);
    }

    [Theory]
    [InlineData("pwa")]
    [InlineData("oauth_client")]
    [InlineData("device")]
    public async Task An_access_token_without_a_real_Session_answers_401(string dcKind)
    {
        await using var host = await OidcTestHost.StartAsync(await NewDatabaseAsync());
        var token = await host.MintAsync(dcKind, deviceId: dcKind == "device" ? Guid.NewGuid() : null, withSession: false);

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.GetPrincipalAsync(token)).StatusCode);
    }

    [Fact]
    public async Task A_Device_access_token_does_not_need_dc_stamp_but_needs_its_current_Session()
    {
        await using var host = await OidcTestHost.StartAsync(await NewDatabaseAsync());
        var token = await host.MintAsync("device", deviceId: Guid.NewGuid(), withStamp: false);

        Assert.Equal(HttpStatusCode.OK, (await host.GetPrincipalAsync(token)).StatusCode);
    }

    [Fact]
    public async Task An_access_token_of_a_user_that_does_not_exist_answers_401()
    {
        await using var host = await OidcTestHost.StartAsync(await NewDatabaseAsync());
        var userId = Guid.NewGuid();
        var token = await host.MintAsync("pwa", userId);
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DeviceCloud.Identity.Infrastructure.Persistence.IdentityDbContext>();
            await db.Users.Where(u => u.Id == new DeviceCloud.Identity.Domain.UserId(userId)).ExecuteDeleteAsync();
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.GetPrincipalAsync(token)).StatusCode);
    }

    // Escenario: cliente de primera parte sembrado una sola vez
    [Fact]
    public async Task First_party_clients_are_seeded_once_and_follow_the_current_public_urls()
    {
        var connectionString = await NewDatabaseAsync();
        for (var i = 0; i < 3; i++)
        {
            await using var host = await OidcTestHost.StartAsync(connectionString, harness: false);
            Assert.Equal(["devicecloud-agent", "devicecloud-android", "devicecloud-pwa"], (await FirstPartyAsync(host)).Select(a => a.ClientId).Order());
        }

        await using var changed = await OidcTestHost.StartAsync(connectionString, harness: false, publicUrls: ["https://mi.nube.example", "http://10.0.0.5:8080/"]);

        var clients = await FirstPartyAsync(changed);
        Assert.Equal(3, clients.Count);
        Assert.Equal(["https://app.devicecloud.invalid/oauth/callback"], clients.Single(c => c.ClientId == "devicecloud-android").RedirectUris); // does not follow PublicUrls
        var pwa = clients.Single(c => c.ClientId == "devicecloud-pwa");
        Assert.Equal(["http://10.0.0.5:8080/auth/callback", "https://mi.nube.example/auth/callback"], pwa.RedirectUris.Order());
        Assert.Equal("public", pwa.ClientType);
        Assert.Empty(clients.Single(c => c.ClientId == "devicecloud-agent").RedirectUris);
    }

    private sealed record ClientRow(string ClientId, string? ClientType, List<string> RedirectUris);

    private static async Task<List<ClientRow>> FirstPartyAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var rows = new List<ClientRow>();
        await foreach (var app in manager.ListAsync())
        {
            var id = (await manager.GetClientIdAsync(app))!;
            if (!id.StartsWith("devicecloud-", StringComparison.Ordinal)) continue;
            rows.Add(new ClientRow(id, await manager.GetClientTypeAsync(app), (await manager.GetRedirectUrisAsync(app)).ToList()));
        }
        return rows;
    }

    // Escenario: anillo cifrado en reposo
    [Fact]
    public async Task The_ring_is_encrypted_with_the_certificate_and_has_no_plain_master_key()
    {
        var directory = TestCertificates.NewDirectory();
        var certificate = TestCertificates.CreatePfx(directory);
        var connectionString = await NewDatabaseAsync();
        await using (await OidcTestHost.StartAsync(connectionString, harness: false, certificatePath: certificate)) { }

        var rows = await ReadRingAsync(connectionString);

        Assert.NotEmpty(rows);
        foreach (var xml in rows)
        {
            Assert.Contains("encryptedSecret", xml);
            Assert.Contains(Convert.ToBase64String(CertificateRawData(certificate)), xml); // identifies the certificate in the key info
            Assert.DoesNotContain("masterKey", xml, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<value>", xml, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static byte[] CertificateRawData(string pfx)
    {
        using var certificate = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12FromFile(pfx, null);
        return certificate.RawData;
    }

    private static async Task<List<string>> ReadRingAsync(string connectionString)
    {
        await using var connection = new Npgsql.NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand("SELECT \"Xml\" FROM identity.data_protection_keys", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync()) rows.Add(reader.GetString(0));
        return rows;
    }

    // Escenario: descifrado con otro anillo (no se puede abrir sin el certificado)
    [Fact]
    public async Task A_host_with_another_certificate_cannot_read_the_ring_and_does_not_regenerate_keys()
    {
        var connectionString = await NewDatabaseAsync();
        string jwks;
        await using (var first = await OidcTestHost.StartAsync(connectionString, harness: false))
            jwks = await first.JwksAsync();
        var other = TestCertificates.CreatePfx(TestCertificates.NewDirectory());

        var error = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await using var second = await OidcTestHost.StartAsync(connectionString, harness: false, certificatePath: other);
            await second.JwksAsync();
        });

        Assert.NotNull(error);
        await using var again = await OidcTestHost.StartAsync(connectionString, harness: false);
        Assert.Equal(jwks, await again.JwksAsync());
    }

    // Configuración: el anillo usa el repositorio de EF Core y el cifrador por certificado
    [Fact]
    public async Task The_composed_host_encrypts_the_ring_with_a_certificate_and_stores_it_with_EF_Core()
    {
        var connectionString = await NewDatabaseAsync(); // reachable: the ring check always runs (final review of E1)
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:DeviceCloud", connectionString);
            b.UseTemporaryBlobRoot();
            b.UseDataProtectionCertificate();
            b.UseSetting("Identity:ApplyMigrationsOnStartup", "false");
            b.UseSetting("Audit:ApplyMigrationsOnStartup", "false");
            b.UseSetting("Identity:PublicUrls:0", "https://nube.example.org");
        });
        _ = factory.Server;

        var options = factory.Services.GetRequiredService<IOptions<KeyManagementOptions>>().Value;

        Assert.IsType<CertificateXmlEncryptor>(options.XmlEncryptor);
        Assert.StartsWith("EntityFrameworkCoreXmlRepository", options.XmlRepository!.GetType().Name);
        var applicationName = factory.Services.GetRequiredService<IOptions<DataProtectionOptions>>().Value.ApplicationDiscriminator;
        Assert.Equal("DeviceCloud", applicationName);
    }

    [Fact]
    public async Task The_oidc_tables_live_in_the_identity_schema_with_their_own_history()
    {
        var connectionString = await NewDatabaseAsync();
        await using var host = await OidcTestHost.StartAsync(connectionString, harness: false);
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OidcDbContext>();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        await using var connection = new Npgsql.NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT string_agg(table_name, ',' ORDER BY table_name) FROM information_schema.tables WHERE table_schema = 'identity'", connection);
        var tables = ((string)(await command.ExecuteScalarAsync())!).Split(',');
        foreach (var expected in new[] { "oidc_applications", "oidc_authorizations", "oidc_scopes", "oidc_tokens", "oidc_keys", "data_protection_keys", "__ef_migrations_history_oidc" })
            Assert.Contains(expected, tables);
    }
}
