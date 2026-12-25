using System.Collections.Concurrent;
using System.Net;
using DeviceCloud.Host.Network;
using DeviceCloud.Integration.Tests.Ingest.Tus;
using DeviceCloud.Integration.Tests.Storage;
using DeviceCloud.Tests.Tus;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>CORS for the origin of the Android app, only on the routes that admit Bearer or no authentication (identity.md 14.2, issue 0223).</summary>
public class CorsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string App = "https://localhost";
    private const string Evil = "https://evil.example";

    private static readonly string[] Methods = ["GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS"];
    private static readonly string[] RequestHeaders =
        ["Authorization", "Content-Type", "If-Match", "If-None-Match", "Range", "Tus-Resumable", "Upload-Length", "Upload-Offset", "Upload-Metadata", "Upload-Defer-Length"];
    private static readonly string[] Exposed =
        ["ETag", "Location", "Retry-After", "Content-Range", "Accept-Ranges", "Content-Length", "Upload-Offset", "Upload-Length", "Upload-Expires",
         "Tus-Resumable", "Tus-Version", "Tus-Extension", "Tus-Max-Size", "DeviceCloud-Upload-Result",
         "Upload-Error", "Date"];

    private const string AnyId = "8b1f0c3a-9d2e-4f57-9a61-2f4f0d3c7e10";

    private async Task<OidcTestHost> StartAsync(params (string Key, string Value)[] settings)
    {
        var database = $"cors_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var all = new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" };
        foreach (var (key, value) in settings) all[key] = value;
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true, settings: all);
    }

    private static async Task<HttpResponseMessage> RequestAsync(OidcTestHost host, HttpMethod method, string path, string? origin,
        string? preflightFor = null, string? bearer = null, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = content };
        if (origin is not null) request.Headers.TryAddWithoutValidation("Origin", origin);
        if (preflightFor is not null)
        {
            request.Headers.TryAddWithoutValidation("Access-Control-Request-Method", preflightFor);
            request.Headers.TryAddWithoutValidation("Access-Control-Request-Headers", "authorization,content-type");
        }
        if (bearer is not null) request.Headers.Authorization = new("Bearer", bearer);
        return await host.SecureClient().SendAsync(request);
    }

    private static Task<HttpResponseMessage> PreflightAsync(OidcTestHost host, string path, string method = "GET", string origin = App) =>
        RequestAsync(host, HttpMethod.Options, path, origin, preflightFor: method);

    private static string[] List(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values)
            ? [.. values.SelectMany(v => v.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))]
            : [];

    private static void AssertAllowed(HttpResponseMessage response, string route, string origin = App)
    {
        Assert.True(List(response, "Access-Control-Allow-Origin") is [var allowed] && allowed == origin,
            $"{route}: {(int)response.StatusCode} without Access-Control-Allow-Origin {origin}");
        Assert.True(List(response, "Access-Control-Allow-Credentials").Length == 0, $"{route}: Access-Control-Allow-Credentials");
        Assert.True(List(response, "Vary").Contains("Origin"), $"{route}: without Vary: Origin");
    }

    /// <summary>A response the app reads: the origin and the headers it may see.</summary>
    private static void AssertReadable(HttpResponseMessage response, HttpStatusCode status, string route)
    {
        Assert.Equal((route, status), (route, response.StatusCode));
        AssertAllowed(response, route);
        Assert.Equal(Exposed.Order(), List(response, "Access-Control-Expose-Headers").Order());
    }

    private static void AssertNoCors(HttpResponseMessage response, string route)
    {
        var present = response.Headers.Where(h => h.Key.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase)).Select(h => h.Key).ToList();
        Assert.True(present.Count == 0, $"{route}: {string.Join(", ", present)}");
    }

    [Fact]
    public async Task A_preflight_of_the_app_on_the_api_answers_204_without_authentication()
    {
        await using var host = await StartAsync();

        using var response = await PreflightAsync(host, $"/api/nodes/{AnyId}/children");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        AssertAllowed(response, "children");
        Assert.Equal(Methods.Order(), List(response, "Access-Control-Allow-Methods").Order());
        Assert.Equal(RequestHeaders.Order(), List(response, "Access-Control-Allow-Headers").Order());
        Assert.Equal(["600"], List(response, "Access-Control-Max-Age"));
    }

    [Theory]
    [InlineData("/api/me", "GET")]
    [InlineData("/api/me/", "GET")]
    [InlineData("/API/ME", "GET")]
    [InlineData("/connect/token", "POST")]
    [InlineData("/connect/revoke", "POST")]
    [InlineData("/connect/userinfo", "GET")]
    [InlineData("/.well-known/openid-configuration", "GET")]
    [InlineData("/.well-known/jwks", "GET")]
    [InlineData("/uploads", "POST")]
    [InlineData("/uploads/" + AnyId, "PATCH")]
    [InlineData("/uploads/" + AnyId, "HEAD")]
    [InlineData("/api/content/some-ticket", "GET")]
    [InlineData("/api/content/some-ticket", "HEAD")]
    public async Task The_routes_of_the_app_answer_the_preflight(string path, string method)
    {
        await using var host = await StartAsync();

        using var response = await PreflightAsync(host, path, method);

        Assert.Equal((path, HttpStatusCode.NoContent), (path, response.StatusCode));
        AssertAllowed(response, path);
    }

    [Theory]
    [InlineData("/api/auth/login", "POST")]
    [InlineData("/api/auth/login/", "POST")]
    [InlineData("/API/AUTH/LOGIN", "POST")]
    [InlineData("/api/auth/consent", "GET")]
    [InlineData("/api/auth/consent", "POST")]
    [InlineData("/connect/authorize", "GET")]
    [InlineData("/api/content/some-ticket", "POST")]
    [InlineData("/api/content/some-ticket", "DELETE")]
    [InlineData("/health/live", "GET")]
    [InlineData("/index.html", "GET")]
    public async Task The_cookie_routes_and_the_rest_never_carry_CORS_headers(string path, string method)
    {
        await using var host = await StartAsync();

        using var preflight = await PreflightAsync(host, path, method);
        using var actual = await RequestAsync(host, new HttpMethod(method), path, App);

        AssertNoCors(preflight, "OPTIONS " + path);
        AssertNoCors(actual, $"{method} {path}");
    }

    [Fact]
    public async Task Another_origin_gets_no_CORS_headers_but_the_answer_varies_by_origin()
    {
        await using var host = await StartAsync();

        foreach (var origin in new[] { Evil, "http://localhost", "https://localhost:8443", "null" })
        {
            using var preflight = await PreflightAsync(host, "/api/me", origin: origin);
            using var actual = await RequestAsync(host, HttpMethod.Get, "/api/me", origin);
            AssertNoCors(preflight, origin);
            AssertNoCors(actual, origin);
            Assert.Contains("Origin", List(actual, "Vary"));
        }
        using var withoutOrigin = await RequestAsync(host, HttpMethod.Get, "/api/me", origin: null);
        AssertNoCors(withoutOrigin, "no Origin");
        Assert.Contains("Origin", List(withoutOrigin, "Vary"));
    }

    [Fact]
    public async Task The_error_answers_carry_the_CORS_headers_too()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "lucia", IdentityRole.User);
        var lucia = await LoginAsync(host, "lucia");

        using var unauthorized = await RequestAsync(host, HttpMethod.Get, "/api/me", App);
        AssertReadable(unauthorized, HttpStatusCode.Unauthorized, "401 /api/me");
        using var forbidden = await RequestAsync(host, HttpMethod.Get, "/api/admin/users", App, bearer: lucia);
        AssertReadable(forbidden, HttpStatusCode.Forbidden, "403 /api/admin/users");
        using var ok = await RequestAsync(host, HttpMethod.Get, "/api/me", App, bearer: lucia);
        AssertReadable(ok, HttpStatusCode.OK, "200 /api/me");
        using var badToken = await RequestAsync(host, HttpMethod.Post, "/connect/token", App,
            content: new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["client_id"] = "devicecloud-android", ["refresh_token"] = "nope" }));
        AssertReadable(badToken, HttpStatusCode.BadRequest, "400 /connect/token");
        using var revoke = await RequestAsync(host, HttpMethod.Post, "/connect/revoke", App,
            content: new FormUrlEncodedContent(new Dictionary<string, string> { ["client_id"] = "devicecloud-android", ["token"] = "nope" }));
        AssertReadable(revoke, HttpStatusCode.OK, "200 /connect/revoke");
        using var userinfo = await RequestAsync(host, HttpMethod.Get, "/connect/userinfo", App);
        AssertReadable(userinfo, HttpStatusCode.Unauthorized, "401 /connect/userinfo");
        using var discovery = await RequestAsync(host, HttpMethod.Get, "/.well-known/openid-configuration", App);
        AssertReadable(discovery, HttpStatusCode.OK, "200 discovery");
        using var content = await RequestAsync(host, HttpMethod.Get, "/api/content/invented", App);
        AssertReadable(content, HttpStatusCode.NotFound, "404 /api/content");
        using var tus = await RequestAsync(host, HttpMethod.Post, "/uploads", App);
        AssertReadable(tus, HttpStatusCode.Unauthorized, "401 /uploads");
        using var unknown = await RequestAsync(host, HttpMethod.Get, "/api/nothing-here", App);
        AssertReadable(unknown, HttpStatusCode.NotFound, "404 /api");
    }

    [Fact]
    public async Task Preflights_do_not_consume_the_rate_limit_and_the_429_is_readable()
    {
        await using var host = await StartAsync(("Identity:RateLimitPerMinute", "3"));
        for (var i = 0; i < 10; i++)
        {
            using var preflight = await PreflightAsync(host, "/connect/token", "POST");
            Assert.Equal(HttpStatusCode.NoContent, preflight.StatusCode);
        }

        Task<HttpResponseMessage> Token() => RequestAsync(host, HttpMethod.Post, "/connect/token", App,
            content: new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["client_id"] = "devicecloud-android", ["refresh_token"] = "nope" }));
        for (var i = 0; i < 3; i++)
        {
            using var within = await Token();
            Assert.Equal(HttpStatusCode.BadRequest, within.StatusCode);
        }
        using var limited = await Token();

        AssertReadable(limited, HttpStatusCode.TooManyRequests, "429 /connect/token");
    }

    [Fact]
    public async Task An_empty_list_disables_CORS()
    {
        // An empty JSON array, or an empty environment variable, reaches configuration as an empty value of the section.
        await using var host = await StartAsync(("Network:Cors:AppOrigins", ""));

        using var preflight = await PreflightAsync(host, "/api/me");
        using var actual = await RequestAsync(host, HttpMethod.Get, "/api/me", App);

        AssertNoCors(preflight, "preflight");
        AssertNoCors(actual, "GET");
        Assert.Equal(HttpStatusCode.Unauthorized, actual.StatusCode);
    }

    [Theory]
    [InlineData("""{}""", new[] { "https://localhost" })]
    [InlineData("""{ "Network": { "Cors": { "AppOrigins": [] } } }""", new string[0])]
    [InlineData("""{ "Network": { "Cors": { "AppOrigins": "" } } }""", new string[0])]
    [InlineData("""{ "Network": { "Cors": { "AppOrigins": ["HTTPS://LocalHost:443"] } } }""", new[] { "https://localhost" })]
    public void The_key_reads_default_empty_and_normalized_origins(string json, string[] expected)
    {
        var configuration = new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json))).Build();

        Assert.Equal(expected, AppCorsSettings.Read(configuration));
    }

    [Fact]
    public async Task The_configured_origins_replace_the_default()
    {
        await using var host = await StartAsync(("Network:Cors:AppOrigins:0", "https://App.Example.org"), ("Network:Cors:AppOrigins:1", "http://10.0.2.2:8100"));

        using var first = await PreflightAsync(host, "/api/me", origin: "https://app.example.org");
        using var second = await PreflightAsync(host, "/api/me", origin: "http://10.0.2.2:8100");
        using var old = await PreflightAsync(host, "/api/me", origin: App);

        AssertAllowed(first, "first", "https://app.example.org");
        AssertAllowed(second, "second", "http://10.0.2.2:8100");
        AssertNoCors(old, "default origin");
    }

    [Theory]
    [InlineData("https://localhost/app")]
    [InlineData("https://localhost/")]
    [InlineData("localhost")]
    [InlineData("*")]
    [InlineData("https://*.example.org")]
    [InlineData("https://user@localhost")]
    [InlineData("https://localhost?a=1")]
    [InlineData("ftp://localhost")]
    public void An_invalid_origin_is_rejected_and_named(string origin)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Network:Cors:AppOrigins:0"] = origin }).Build();

        var failure = Assert.Throws<InvalidOperationException>(() => AppCorsSettings.Read(configuration)).Message;

        Assert.Contains("Network:Cors:AppOrigins", failure);
        Assert.Contains(origin, failure);
        Assert.Contains("without path", failure);
    }

    // Runs the real Host as a process: Program turns the failure into a message and exit code 1, before building the application.
    [Fact]
    public async Task An_invalid_origin_stops_the_Host_with_a_message_and_exit_code_1()
    {
        var info = new System.Diagnostics.ProcessStartInfo("dotnet", $"\"{Path.Combine(AppContext.BaseDirectory, "DeviceCloud.Host.dll")}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        info.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        info.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        info.Environment["ConnectionStrings__DeviceCloud"] = fixture.ConnectionStringFor("postgres");
        info.Environment["DataProtection__CertificatePath"] = TestCertificates.DefaultPath;
        info.Environment["Identity__PublicUrls__0"] = "https://nube.example.org";
        info.Environment["Network__Cors__AppOrigins__0"] = "https://localhost/app";

        using var process = System.Diagnostics.Process.Start(info)!;
        var output = Task.WhenAll(process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            Assert.Fail("The Host did not exit. Output: " + string.Concat(await output));
        }

        var text = string.Concat(await output);
        Assert.Equal(1, process.ExitCode);
        Assert.Contains("Device Cloud cannot start: Network:Cors:AppOrigins", text);
    }

    [Fact]
    public async Task The_app_uploads_over_tus_and_reads_the_protocol_headers()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        client.Http.DefaultRequestHeaders.TryAddWithoutValidation("Origin", App);
        var upload = await w.RegisterAsync(w.Movil, 1024);

        using var created = await client.CreateAsync("/uploads", 1024, TusWorld.Metadata(upload));
        AssertReadable(created, HttpStatusCode.Created, "POST /uploads");
        var location = new Uri(client.Http.BaseAddress!, created.Headers.Location!);
        using var patched = await client.PatchAsync(location, 0, upload.Data.OpenAt(0));

        AssertReadable(patched, HttpStatusCode.NoContent, "PATCH /uploads");
        Assert.NotEmpty(List(patched, "Upload-Offset"));
        Assert.NotEmpty(List(patched, "DeviceCloud-Upload-Result"));
    }

    [Fact]
    public async Task A_video_with_an_inline_ticket_is_read_by_ranges_from_the_app()
    {
        await using var host = await StartAsync();
        var lucia = await ContentTicketEndpointsTests.LuciaAsync(host);
        byte[] video = [0, 0, 0, 0x20, .. "ftypisom"u8, .. new byte[4096]];
        var node = await ContentTicketEndpointsTests.CommitAsync(host, lucia, "video.mp4", video);
        using var ticket = await SendAsync(host, HttpMethod.Post, $"/api/nodes/{node}/content-tickets", new { disposition = "inline" }, lucia.Bearer);
        Assert.Equal(HttpStatusCode.Created, ticket.StatusCode);
        var url = (await JsonAsync(ticket)).GetProperty("url").GetString()!;

        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Origin", App);
        request.Headers.TryAddWithoutValidation("Range", "bytes=0-");
        using var response = await host.SecureClient().SendAsync(request);

        AssertReadable(response, HttpStatusCode.PartialContent, "GET /api/content");
        Assert.NotEmpty(List(response, "Content-Range"));
    }
    private const string Secret = "secret-detail-of-the-exception";

    private async Task<OidcTestHost> StartFailingAsync(ErrorLog log)
    {
        var database = $"cors_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        // A real server: TestServer rethrows the exception to the caller instead of answering as Kestrel does. And Production:
        // in Development the developer exception page answers, with the exception in the body.
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true, logProvider: log,
            settings: new Dictionary<string, string> { ["environment"] = "Production" },
            configureServices: services => services.AddSingleton<IStartupFilter, FailingEndpoints>(), kestrel: true);
    }

    private static async Task<HttpResponseMessage> GetAsync(OidcTestHost host, string path, string origin = App, CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation("Origin", origin);
        return await host.Client().SendAsync(request, ct);
    }

    [Fact]
    public async Task An_unhandled_exception_is_a_500_problem_the_app_can_read()
    {
        var log = new ErrorLog();
        await using var host = await StartFailingAsync(log);

        var response = await GetAsync(host, "/api/test/boom");

        AssertReadable(response, HttpStatusCode.InternalServerError, "/api/test/boom");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Secret, body);
        Assert.Contains("500", body);
        Assert.Contains(log.Errors, e => e.Message == Secret);
    }

    [Fact]
    public async Task A_bad_request_exception_keeps_its_status_and_is_readable()
    {
        await using var host = await StartFailingAsync(new ErrorLog());

        var response = await GetAsync(host, "/api/test/too-large");

        AssertReadable(response, HttpStatusCode.RequestEntityTooLarge, "/api/test/too-large");
    }

    [Fact]
    public async Task A_failure_after_the_response_started_cuts_the_connection()
    {
        await using var host = await StartFailingAsync(new ErrorLog());

        await Assert.ThrowsAnyAsync<HttpRequestException>(async () =>
            await (await GetAsync(host, "/api/test/started")).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_request_the_client_aborts_is_not_logged_as_an_error()
    {
        var log = new ErrorLog();
        var endpoints = new TaskCompletionSource();
        FailingEndpoints.Waiting = endpoints;
        await using (var host = await StartFailingAsync(log))
        {
            using var abort = new CancellationTokenSource();
            var call = GetAsync(host, "/api/test/wait", ct: abort.Token);
            await endpoints.Task;
            await abort.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        } // disposing the server waits for the request to end

        Assert.DoesNotContain(log.Errors, e => e is OperationCanceledException);
    }

    private sealed class FailingEndpoints : IStartupFilter
    {
        public static TaskCompletionSource? Waiting;

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.Run(async context =>
            {
                switch (context.Request.Path.Value)
                {
                    case "/api/test/boom":
                        throw new InvalidOperationException(Secret);
                    case "/api/test/too-large":
                        throw new BadHttpRequestException(Secret, StatusCodes.Status413PayloadTooLarge);
                    case "/api/test/started":
                        await context.Response.WriteAsync("partial");
                        await context.Response.Body.FlushAsync();
                        throw new InvalidOperationException(Secret);
                    case "/api/test/wait":
                        Waiting!.TrySetResult();
                        await Task.Delay(Timeout.Infinite, context.RequestAborted);
                        break;
                    default:
                        context.Response.StatusCode = StatusCodes.Status404NotFound;
                        break;
                }
            });
        };
    }

    private sealed class ErrorLog : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<Exception> Errors { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error && exception is not null)
                Errors.Enqueue(exception);
        }

        public void Dispose() { }
    }
}
