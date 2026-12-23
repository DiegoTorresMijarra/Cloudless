using System.Net;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace DeviceCloud.Integration.Tests;

/// <summary>A throwaway directory that stands for the output of <c>ng build</c> (dist/devicecloud-pwa/browser).</summary>
public sealed class PwaBuildDirectory : IDisposable
{
    public const string IndexHtml = "<!doctype html><html><head><base href=\"/\"></head><body><app-root></app-root><script src=\"main-TEST.js\" type=\"module\"></script></body></html>";
    public const string MainJs = "console.log('main');";

    public string Path { get; } = Directory.CreateTempSubdirectory("devicecloud-pwa-").FullName;

    public PwaBuildDirectory()
    {
        File.WriteAllText(System.IO.Path.Combine(Path, "index.html"), IndexHtml);
        File.WriteAllText(System.IO.Path.Combine(Path, "main-TEST.js"), MainJs);
        File.WriteAllText(System.IO.Path.Combine(Path, "ngsw.json"), "{\"configVersion\":1}");
        File.WriteAllText(System.IO.Path.Combine(Path, "ngsw-worker.js"), "/* service worker */");
        File.WriteAllText(System.IO.Path.Combine(Path, "manifest.webmanifest"), "{\"name\":\"Device Cloud\"}");
        Directory.CreateDirectory(System.IO.Path.Combine(Path, "media"));
        File.WriteAllText(System.IO.Path.Combine(Path, "media", "logo.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\"/>");
        // safety-worker.js and worker-basic.min.js are deliberately missing: they must answer 404, never index.html.
    }

    public void Dispose() => Directory.Delete(Path, recursive: true);
}

/// <summary>
/// Issue 0035 (server side, Q30): the Host serves the output of <c>ng build</c> on the same origin as the API, with the
/// fallback of the SPA to <c>index.html</c> and the CSP of pwa.md section 12. These tests run the Host without a database.
/// </summary>
public sealed class PwaHostingTests : IClassFixture<PwaBuildDirectory>, IDisposable
{
    /// <summary>pwa.md section 12, with the user decision of 2026-12-01 (base-uri 'self', Trusted Types policy devicecloud-sw).</summary>
    public const string Csp =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' blob: data:; media-src 'self'; " +
        "connect-src 'self'; font-src 'self'; object-src 'none'; frame-src 'self'; base-uri 'self'; form-action 'self'; " +
        "frame-ancestors 'none'; require-trusted-types-for 'script'; trusted-types angular angular#bundler devicecloud-sw";

    private readonly WebApplicationFactory<Program> _factory;

    public PwaHostingTests(PwaBuildDirectory pwa) =>
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("Pwa:RootPath", pwa.Path));

    public void Dispose() => _factory.Dispose();

    private HttpClient Client() => _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values)
            ? string.Join(", ", values)
            : null;

    [Theory]
    [InlineData("/")]
    [InlineData("/index.html")]
    [InlineData("/login")]
    [InlineData("/auth/callback")]
    [InlineData("/account")]
    [InlineData("/admin/users/3f2c")]
    [InlineData("/invitation?x=1")]
    [InlineData("/apix")] // not under the /api segment
    public async Task Documents_of_the_SPA_are_index_html_with_the_CSP(string path)
    {
        using var response = await Client().GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(PwaBuildDirectory.IndexHtml, await response.Content.ReadAsStringAsync());
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Csp, Header(response, "Content-Security-Policy"));
        Assert.Equal("no-cache", Header(response, "Cache-Control"));
        Assert.Equal("nosniff", Header(response, "X-Content-Type-Options"));
    }

    [Fact]
    public async Task HEAD_of_a_route_of_the_SPA_answers_like_GET_without_body()
    {
        using var response = await Client().SendAsync(new HttpRequestMessage(HttpMethod.Head, "/account"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Csp, Header(response, "Content-Security-Policy"));
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData("/main-TEST.js", PwaBuildDirectory.MainJs, "text/javascript")]
    [InlineData("/media/logo.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\"/>", "image/svg+xml")]
    [InlineData("/manifest.webmanifest", "{\"name\":\"Device Cloud\"}", "application/manifest+json")]
    public async Task Files_of_the_build_are_served_with_the_CSP(string path, string content, string mediaType)
    {
        using var response = await Client().GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(content, await response.Content.ReadAsStringAsync());
        Assert.Equal(mediaType, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Csp, Header(response, "Content-Security-Policy"));
        Assert.Equal("nosniff", Header(response, "X-Content-Type-Options"));
    }

    [Theory]
    [InlineData("/ngsw.json")]
    [InlineData("/ngsw-worker.js")]
    public async Task Files_of_the_service_worker_are_never_cached(string path)
    {
        using var response = await Client().GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-cache", Header(response, "Cache-Control"));
    }

    [Theory]
    [InlineData("/safety-worker.js")]
    [InlineData("/worker-basic.min.js")]
    public async Task A_missing_file_of_the_service_worker_is_404_and_not_the_fallback(string path)
    {
        using var response = await Client().GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("<app-root>", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/api")]
    [InlineData("/api/nothing-here")]
    [InlineData("/connect/nothing-here")]
    [InlineData("/uploads/nothing-here")]
    [InlineData("/.well-known/nothing-here")]
    [InlineData("/health/nothing-here")]
    [InlineData("/metrics")]
    public async Task Reserved_prefixes_never_fall_back_to_the_SPA(string path)
    {
        using var response = await Client().GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("<app-root>", await response.Content.ReadAsStringAsync());
        Assert.Null(Header(response, "Content-Security-Policy"));
    }

    // Issue 0175: the revalidation of a cached file is a response of the PWA too.
    [Theory]
    [InlineData("/main-TEST.js")]
    [InlineData("/index.html")]
    [InlineData("/ngsw.json")]
    public async Task A_304_of_a_file_of_the_build_keeps_the_CSP(string path)
    {
        var client = Client();
        using var first = await client.GetAsync(path);
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.IfNoneMatch.Add(first.Headers.ETag!);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotModified, response.StatusCode);
        Assert.Equal(Csp, Header(response, "Content-Security-Policy"));
        Assert.Equal("nosniff", Header(response, "X-Content-Type-Options"));
    }

    // Issue 0175: what the exact value above must keep if somebody ever edits it (and the constant with it).
    [Fact]
    public async Task The_CSP_allows_no_inline_script_no_eval_and_no_framing_and_requires_Trusted_Types()
    {
        using var response = await Client().GetAsync("/");
        var directives = Header(response, "Content-Security-Policy")!.Split(';', StringSplitOptions.TrimEntries)
            .Select(d => d.Split(' ')).ToDictionary(d => d[0], d => d[1..]);

        Assert.Equal(["'self'"], directives["script-src"]);
        Assert.Equal(["'none'"], directives["frame-ancestors"]);
        Assert.Equal(["'script'"], directives["require-trusted-types-for"]);
        Assert.NotEmpty(directives["trusted-types"]);
        Assert.Equal(["style-src"], directives.Where(d => d.Value.Contains("'unsafe-inline'")).Select(d => d.Key));
        Assert.DoesNotContain(directives.Values.SelectMany(v => v), v => v is "'unsafe-eval'" or "*");
    }

    [Fact]
    public async Task Health_keeps_its_own_response()
    {
        using var response = await Client().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Null(Header(response, "Content-Security-Policy"));
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    public async Task Only_GET_and_HEAD_fall_back_to_the_SPA(string method)
    {
        using var response = await Client().SendAsync(new HttpRequestMessage(new HttpMethod(method), "/login"));

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(Header(response, "Content-Security-Policy"));
    }

    [Fact]
    public async Task A_path_that_escapes_the_build_directory_is_not_served()
    {
        using var response = await Client().GetAsync("/..%2F..%2Fetc%2Fpasswd");

        Assert.DoesNotContain("root:", await response.Content.ReadAsStringAsync());
    }
}

/// <summary>Issue 0035: without <c>Pwa:RootPath</c> (development, integration tests) the Host starts and serves no SPA.</summary>
public sealed class PwaHostingDisabledTests
{
    [Fact]
    public async Task Without_a_root_path_the_Host_starts_and_routes_of_the_SPA_are_404()
    {
        await using var factory = new WebApplicationFactory<Program>();
        var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/login")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/")).StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_root_path_without_index_html_stops_the_Host(bool directoryExists)
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "devicecloud-pwa-missing-" + Guid.NewGuid().ToString("N"));
        if (directoryExists)
            Directory.CreateDirectory(path);
        try
        {
            using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("Pwa:RootPath", path));
            var ex = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
            var message = string.Join(" | ", Chain(ex).Select(e => e.Message));
            Assert.Contains("Pwa:RootPath", message);
            Assert.Contains(path, message);
        }
        finally
        {
            if (directoryExists)
                Directory.Delete(path);
        }
    }

    private static IEnumerable<Exception> Chain(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
            yield return e;
    }
}

/// <summary>Issue 0035 with the Identity module registered: OpenIddict and the API keep their own responses next to the SPA.</summary>
public sealed class PwaHostingWithIdentityTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private async Task<OidcTestHost> StartAsync(string pwaRoot)
    {
        var database = $"pwa_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: false,
            settings: new Dictionary<string, string> { ["Pwa:RootPath"] = pwaRoot });
    }

    [Fact]
    public async Task Discovery_and_API_answer_as_before_and_routes_of_the_SPA_get_the_CSP()
    {
        using var pwa = new PwaBuildDirectory();
        await using var host = await StartAsync(pwa.Path);
        var client = host.Client();

        using var discovery = await client.GetAsync("/.well-known/openid-configuration");
        Assert.Equal(HttpStatusCode.OK, discovery.StatusCode);
        Assert.Equal("application/json", discovery.Content.Headers.ContentType?.MediaType);
        Assert.False(discovery.Headers.Contains("Content-Security-Policy"));

        using var status = await client.GetAsync("/api/setup/status");
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        Assert.False(status.Headers.Contains("Content-Security-Policy"));

        using var unknownApi = await client.GetAsync("/api/does-not-exist");
        Assert.Equal(HttpStatusCode.NotFound, unknownApi.StatusCode);
        Assert.False(unknownApi.Headers.Contains("Content-Security-Policy"));

        using var authorize = await client.GetAsync("/connect/authorize");
        Assert.NotEqual(HttpStatusCode.OK, authorize.StatusCode);
        Assert.False(authorize.Headers.Contains("Content-Security-Policy"));

        using var spa = await client.GetAsync("/auth/callback?code=x&state=y");
        Assert.Equal(HttpStatusCode.OK, spa.StatusCode);
        Assert.Equal(PwaHostingTests.Csp, string.Join(", ", spa.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal(PwaBuildDirectory.IndexHtml, await spa.Content.ReadAsStringAsync());
    }
}
