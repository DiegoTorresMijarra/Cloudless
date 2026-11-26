using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using DeviceCloud.Api.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static OpenIddict.Server.OpenIddictServerEvents;
using Xunit;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>
/// Host of the 0022 tests. With <c>harness</c> it also enables the client credentials grant, which the product does not
/// offer, so tests can mint access tokens with any <c>dc_*</c> claim, and maps <c>/test/principal</c>, a protected endpoint
/// that returns the <c>CurrentPrincipal</c> (the harness of the Gherkin scenarios).
/// </summary>
internal sealed class OidcTestHost : IAsyncDisposable
{
    public const string MinterClient = "test-minter";
    public const string MinterSecret = "test-minter-secret";

    public WebApplicationFactory<Program> Factory { get; }

    private OidcTestHost(WebApplicationFactory<Program> factory) => Factory = factory;

    public static async Task<OidcTestHost> StartAsync(string connectionString, bool harness = true, string? certificatePath = null,
        string[]? publicUrls = null)
    {
        publicUrls ??= ["https://nube.example.org", "http://192.168.1.10:8080"];
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:DeviceCloud", connectionString);
            b.UseDataProtectionCertificate(certificatePath);
            for (var i = 0; i < publicUrls.Length; i++)
                b.UseSetting($"Identity:PublicUrls:{i}", publicUrls[i]);
            b.UseSetting("Identity:Argon2:MemoryKiB", "19456");
            b.UseSetting("Identity:Argon2:Iterations", "2");
            if (harness)
                b.ConfigureServices(AddHarness);
        });
        _ = factory.Server; // starts the Host: migrations, keys and clients
        var host = new OidcTestHost(factory);
        if (harness)
            await host.EnsureMinterAsync();
        return host;
    }

    private static void AddHarness(IServiceCollection services)
    {
        services.AddOpenIddict().AddServer(o =>
        {
            o.AllowClientCredentialsFlow();
            o.AddEventHandler<HandleTokenRequestContext>(b => b.UseInlineHandler(context =>
            {
                if (!context.Request.IsClientCredentialsGrantType())
                    return default;

                var identity = new ClaimsIdentity("test", Claims.Name, Claims.Role);
                foreach (var name in new[] { Claims.Subject, "dc_role", "dc_kind", "dc_device", "dc_session", "dc_stamp" })
                    if ((string?)context.Request[name] is { Length: > 0 } value)
                        identity.AddClaim(new Claim(name, value).SetDestinations(Destinations.AccessToken));

                var principal = new ClaimsPrincipal(identity);
                if ((string?)context.Request["lifetime"] is { Length: > 0 } seconds)
                    principal.SetAccessTokenLifetime(TimeSpan.FromSeconds(int.Parse(seconds)));
                context.SignIn(principal);
                return default;
            }));
        });
        // With passthrough the token request goes to the product endpoint; the harness answers it from the event handler instead.
        services.Configure<OpenIddict.Server.AspNetCore.OpenIddictServerAspNetCoreOptions>(o => o.EnableTokenEndpointPassthrough = false);
        services.AddTransient<IStartupFilter, HarnessEndpoints>();
    }

    private sealed class HarnessEndpoints : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseEndpoints(e => e.MapGet("/test/principal", (ICurrentPrincipalAccessor accessor) => Results.Text(System.Text.Json.JsonSerializer.Serialize(accessor.Current, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }), "application/json")).RequireCurrentPrincipal());
        };
    }

    private async Task EnsureMinterAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        if (await manager.FindByClientIdAsync(MinterClient) is not null)
            return;
        await manager.CreateAsync(new OpenIddictApplicationDescriptor
        {
            ClientId = MinterClient,
            ClientSecret = MinterSecret,
            Permissions = { Permissions.Endpoints.Token, Permissions.GrantTypes.ClientCredentials },
        });
    }

    public HttpClient Client(bool followRedirects = false) =>
        Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = followRedirects });

    /// <summary>An access token whose claims the test chooses (dc_kind, dc_device...).</summary>
    public async Task<string> MintAsync(string? kind, Guid? userId = null, Guid? deviceId = null, Guid? sessionId = null,
        string role = "user", int? lifetimeSeconds = null)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = MinterClient,
            ["client_secret"] = MinterSecret,
            ["sub"] = (userId ?? Guid.NewGuid()).ToString(),
            ["dc_role"] = role,
            ["dc_session"] = (sessionId ?? Guid.NewGuid()).ToString(),
        };
        if (kind is not null) form["dc_kind"] = kind;
        if (deviceId is not null) form["dc_device"] = deviceId.ToString()!;
        if (lifetimeSeconds is not null) form["lifetime"] = lifetimeSeconds.Value.ToString();

        using var response = await Client().PostAsync("/connect/token", new FormUrlEncodedContent(form));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("access_token").GetString()!;
    }

    public async Task<HttpResponseMessage> GetPrincipalAsync(string? bearer)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/test/principal");
        if (bearer is not null) request.Headers.Authorization = new("Bearer", bearer);
        return await Client().SendAsync(request);
    }

    public async Task<string> JwksAsync() => await Client().GetStringAsync("/.well-known/jwks");

    public ValueTask DisposeAsync() => Factory.DisposeAsync();
}
