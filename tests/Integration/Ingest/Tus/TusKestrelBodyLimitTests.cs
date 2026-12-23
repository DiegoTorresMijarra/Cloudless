using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Tests.Tus;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net;
using System.Text.Json;
using Xunit;

namespace DeviceCloud.Integration.Tests.Ingest.Tus;

/// <summary>
/// Kestrel refuses a body over 30 000 000 bytes, below the MaxPatchBytes of /uploads (ingest.md 6.2 and 8). Only a real Kestrel applies that limit: the
/// world is set up over TestServer and a second Host, on the same database and staging, serves the requests of these tests.
/// </summary>
public sealed class TusKestrelBodyLimitTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const long MiB = 1024 * 1024;
    private const long KestrelDefault = 30_000_000;
    private static readonly TimeSpan ContinueWait = TimeSpan.FromMinutes(10); // above HttpClient.Timeout (100 s)

    private sealed class Kestrel(OidcTestHost host, BodyLimitProbe probe) : IAsyncDisposable
    {
        public BodyLimitProbe Probe => probe;

        public HttpClient Http(string? token)
        {
            // With Expect: 100-continue a refusal arrives as a response instead of a broken pipe while the body is still being sent. That only
            // holds while the client waits for the server: by default it sends the body anyway after a second, which a loaded machine can take.
            // So it waits longer than the request may last, and the body travels only once the server has asked for it with 100 Continue.
            var handler = new SocketsHttpHandler { Expect100ContinueTimeout = ContinueWait, AllowAutoRedirect = false, UseProxy = false };
            var http = new HttpClient(handler) { BaseAddress = host.Factory.ClientOptions.BaseAddress };
            http.DefaultRequestHeaders.ExpectContinue = true;
            if (token is not null) http.DefaultRequestHeaders.Authorization = new("Bearer", token);
            http.DefaultRequestHeaders.TryAddWithoutValidation("DeviceCloud-Protocol", "1");
            return http;
        }

        public TusTestClient Tus(string token) => new(Http(token));

        public ValueTask DisposeAsync() => host.DisposeAsync();
    }

    /// <summary>The body size limit of each request as it was when the pipeline finished with it.</summary>
    private sealed class BodyLimitProbe : IStartupFilter
    {
        public ConcurrentQueue<(string Method, string Path, long? Limit)> Seen { get; } = new();

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (HttpContext http, RequestDelegate then) =>
            {
                var feature = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
                await then(http);
                Seen.Enqueue((http.Request.Method, http.Request.Path, feature?.MaxRequestBodySize));
            });
            next(app);
        };
    }

    private static async Task<Kestrel> StartKestrelAsync(TusWorld w, long? maxPatchBytes = null)
    {
        var connectionString = w.Host.Factory.Services.GetRequiredService<IConfiguration>()["ConnectionStrings:DeviceCloud"]!;
        var settings = new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000", ["Ingest:Staging:RootPath"] = w.StagingRoot };
        if (maxPatchBytes is { } max) settings["Ingest:MaxPatchBytes"] = max.ToString();
        var probe = new BodyLimitProbe();
        var host = await OidcTestHost.StartAsync(connectionString, harness: false, settings: settings, kestrel: true,
            configureServices: s => s.AddSingleton<IStartupFilter>(probe));
        return new Kestrel(host, probe);
    }

    private static Stream Body(TusGeneratedData data, long length, bool chunked, out long? declared)
    {
        declared = chunked ? null : length;
        return new TusLimitedStream(data.OpenAt(0), length);
    }

    // ---- within MaxPatchBytes ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_PATCH_over_the_Kestrel_default_and_within_MaxPatchBytes_is_stored(bool chunked)
    {
        await using var w = await TusWorld.StartAsync(fixture);
        await using var kestrel = await StartKestrelAsync(w);
        var client = kestrel.Tus(w.MovilToken);
        var (location, upload) = await CreateOverKestrelAsync(w, client, 200 * MiB);
        var body = Body(upload.Data, 40 * MiB, chunked, out var declared);

        using var response = await Answer(client.PatchAsync(location, 0, body, declared));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(40 * MiB, await w.OffsetOfAsync(upload.UploadId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_creation_with_upload_over_the_Kestrel_default_is_stored(bool chunked)
    {
        await using var w = await TusWorld.StartAsync(fixture);
        await using var kestrel = await StartKestrelAsync(w);
        var client = kestrel.Tus(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 200 * MiB);
        var body = Body(upload.Data, 40 * MiB, chunked, out var declared);

        using var response = await Answer(client.CreateAsync("/uploads", 200 * MiB, TusWorld.Metadata(upload), body, declared));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(40 * MiB, await w.OffsetOfAsync(upload.UploadId));
    }

    // ---- over MaxPatchBytes ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false, 0L)]
    // Chunked: the bytes up to MaxPatchBytes are kept and the rest is cut off (ingest.md 6.2).
    [InlineData(true, 32 * MiB)]
    public async Task A_PATCH_over_MaxPatchBytes_is_413_patch_too_large(bool chunked, long stored)
    {
        await using var w = await TusWorld.StartAsync(fixture);
        await using var kestrel = await StartKestrelAsync(w, 32 * MiB);
        var client = kestrel.Tus(w.MovilToken);
        var (location, upload) = await CreateOverKestrelAsync(w, client, 200 * MiB);
        var body = Body(upload.Data, 36 * MiB, chunked, out var declared);

        using var response = await Answer(client.PatchAsync(location, 0, body, declared));

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.RequestEntityTooLarge, "patch_too_large");
        Assert.Equal(stored, await w.OffsetOfAsync(upload.UploadId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_creation_with_upload_over_MaxPatchBytes_is_413_patch_too_large(bool chunked)
    {
        await using var w = await TusWorld.StartAsync(fixture);
        await using var kestrel = await StartKestrelAsync(w, 32 * MiB);
        var client = kestrel.Tus(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 200 * MiB);
        var body = Body(upload.Data, 36 * MiB, chunked, out var declared);

        using var response = await Answer(client.CreateAsync("/uploads", 200 * MiB, TusWorld.Metadata(upload), body, declared));

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.RequestEntityTooLarge, "patch_too_large");
        // Declared: nothing is created. Chunked: the resource exists, keeps MaxPatchBytes and the refusal says where to resume.
        Assert.Equal(chunked, response.Headers.Location is not null);
        if (chunked) Assert.Equal(32 * MiB, await w.OffsetOfAsync(upload.UploadId));
    }

    // ---- only /uploads, only after authenticating -----------------------------------------------------------------------------------

    [Fact]
    public async Task The_limit_is_lifted_only_for_an_authenticated_uploader_on_uploads()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        await using var kestrel = await StartKestrelAsync(w);
        var upload = await w.RegisterAsync(w.Movil, MiB);
        var client = kestrel.Tus(w.MovilToken);

        using var created = await client.CreateAsync("/uploads", MiB, TusWorld.Metadata(upload));
        using var anonymous = await kestrel.Http(null).PatchAsync("/uploads/x", new ByteArrayContent([1]));
        var otherKind = await w.Host.MintAsync("oauth_client", userId: w.Lucia);
        using var forbidden = await kestrel.Http(otherKind).PatchAsync("/uploads/x", new ByteArrayContent([1]));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        var seen = kestrel.Probe.Seen.Where(r => r.Path.StartsWith("/uploads", StringComparison.Ordinal)).ToList();
        Assert.Equal([null, KestrelDefault, KestrelDefault], seen.Select(r => r.Limit));
    }

    [Fact]
    public async Task The_rest_of_the_API_keeps_the_Kestrel_limit()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        await using var kestrel = await StartKestrelAsync(w);
        var json = new byte[31_000_000];
        Array.Fill(json, (byte)' ');
        var content = new ByteArrayContent(json);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/nodes/{w.PersonalRoot}/folders") { Content = content };

        using var response = await kestrel.Http(w.LuciaPwa).SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Contains(kestrel.Probe.Seen, r => r.Path.StartsWith("/api/nodes", StringComparison.Ordinal) && r.Limit == KestrelDefault);
    }

    /// <summary>Kestrel may cut the connection while the body is still being sent: that is a failure of the test, not an error of it.</summary>
    private static async Task<HttpResponseMessage> Answer(Task<HttpResponseMessage> sending)
    {
        try
        {
            return await sending;
        }
        catch (HttpRequestException e)
        {
            Assert.Fail($"The server cut the request instead of answering it: {e.InnerException?.Message ?? e.Message}");
            throw;
        }
    }

    private static async Task<(Uri Location, TusWorld.Registered Upload)> CreateOverKestrelAsync(TusWorld w, TusTestClient client, long size)
    {
        var upload = await w.RegisterAsync(w.Movil, size);
        using var response = await client.CreateAsync("/uploads", size, TusWorld.Metadata(upload));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (new Uri(client.Http.BaseAddress!, response.Headers.Location!), upload);
    }
}
