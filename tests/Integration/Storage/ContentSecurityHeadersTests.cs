using System.Net;
using System.Security.Cryptography;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0175 (storage.md 12.4): the security headers of everything that serves content, also where the tests of 0139-0141 do not look: the ZIP, the
/// error answers and the 304 of a thumbnail. The <c>401</c> of a route that asks for credentials is left out: the authentication
/// middleware answers it, like in every other route of the API, before the endpoint and without anything of the content.
/// </summary>
public sealed class ContentSecurityHeadersTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Sandbox = "default-src 'none'; frame-ancestors 'self'; sandbox";

    private async Task<OidcTestHost> StartAsync()
    {
        var database = $"headers_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
    }

    private static async Task<HttpResponseMessage> RequestAsync(OidcTestHost host, string url, string? bearer = null, HttpMethod? method = null, string? ifNoneMatch = null)
    {
        var request = new HttpRequestMessage(method ?? HttpMethod.Get, url);
        if (bearer is not null)
            request.Headers.Authorization = new("Bearer", bearer);
        if (ifNoneMatch is not null)
            request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        return await host.SecureClient().SendAsync(request);
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values) ? string.Join(",", values) : null;

    private static void AssertContentHeaders(string what, HttpResponseMessage response)
    {
        var expected = new (string Name, string Value)[]
        {
            ("X-Content-Type-Options", "nosniff"),
            ("Cross-Origin-Resource-Policy", "same-origin"),
            ("Referrer-Policy", "no-referrer"),
            ("Cache-Control", "no-store, private"),
            ("Content-Security-Policy", Sandbox),
        };
        var actual = expected.Select(h => (h.Name, Value: h.Name == "Cache-Control"
            ? string.Join(", ", (Header(response, h.Name) ?? "").Split(", ").Order(StringComparer.Ordinal))
            : Header(response, h.Name) ?? ""));
        Assert.Equal(expected.Select(h => $"{what} {h.Name}: {h.Value}"), actual.Select(h => $"{what} {h.Name}: {h.Value}"));
    }

    private static async Task<string> TicketUrlAsync(OidcTestHost host, string bearer, string path, object? body)
    {
        var response = await SendAsync(host, HttpMethod.Post, path, body, bearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("url").GetString()!;
    }

    [Fact]
    public async Task The_ZIP_carries_the_content_headers_in_GET_and_HEAD()
    {
        await using var host = await StartAsync();
        var lucia = await ContentTicketEndpointsTests.LuciaAsync(host);
        await ContentTicketEndpointsTests.CommitAsync(host, lucia, "a.png", ContentTicketEndpointsTests.Png(100));
        var url = await TicketUrlAsync(host, lucia.Bearer, $"/api/nodes/{lucia.Root}/zip-tickets", null);

        var head = await RequestAsync(host, url, method: HttpMethod.Head);
        var get = await RequestAsync(host, url);

        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        foreach (var (what, response) in new[] { ("HEAD", head), ("GET", get) })
        {
            Assert.Equal("application/zip", response.Content.Headers.ContentType!.ToString());
            Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
            AssertContentHeaders(what, response);
        }
    }

    [Fact]
    public async Task Every_error_answer_of_the_content_routes_carries_the_content_headers()
    {
        await using var host = await StartAsync();
        var lucia = await ContentTicketEndpointsTests.LuciaAsync(host);
        var bytes = ContentTicketEndpointsTests.Png(100, 8);
        var node = await ContentTicketEndpointsTests.CommitAsync(host, lucia, "a.png", bytes);
        var inline = await TicketUrlAsync(host, lucia.Bearer, $"/api/nodes/{node}/content-tickets", new { disposition = "inline" });
        var invented = "/api/content/" + new string('A', 43);
        var errors = new List<(string What, HttpStatusCode Status, HttpResponseMessage Response)>
        {
            ("GET invented ticket", HttpStatusCode.NotFound, await RequestAsync(host, invented)),
            ("HEAD invented ticket", HttpStatusCode.NotFound, await RequestAsync(host, invented, method: HttpMethod.Head)),
            ("unknown Node", HttpStatusCode.NotFound, await RequestAsync(host, $"/api/nodes/{Guid.NewGuid()}/content", lucia.Bearer)),
            ("unknown Version", HttpStatusCode.NotFound, await RequestAsync(host, $"/api/nodes/{node}/content?versionId={Guid.NewGuid()}", lucia.Bearer)),
            ("a Folder", HttpStatusCode.BadRequest, await RequestAsync(host, $"/api/nodes/{lucia.Root}/content", lucia.Bearer)),
        };
        await host.Factory.Services.GetRequiredService<IBlobStore>().DeleteAsync(new BlobHash(Convert.ToHexStringLower(SHA256.HashData(bytes))), default);
        errors.Add(("Blob missing by id", HttpStatusCode.InternalServerError, await RequestAsync(host, $"/api/nodes/{node}/content", lucia.Bearer)));
        errors.Add(("Blob missing by ticket", HttpStatusCode.InternalServerError, await RequestAsync(host, inline)));

        foreach (var (what, status, response) in errors)
        {
            Assert.Equal((what, status), (what, response.StatusCode));
            AssertContentHeaders(what, response);
        }
    }

    /// <summary>storage.md 12.4 only asks <c>nosniff</c> of a thumbnail; it must hold whatever the status.</summary>
    [Fact]
    public async Task Every_answer_of_a_thumbnail_is_nosniff_the_304_and_the_errors_too()
    {
        await using var host = await StartAsync();
        var lucia = await ContentTicketEndpointsTests.LuciaAsync(host);
        using var bitmap = new SkiaSharp.SKBitmap(800, 600);
        bitmap.Erase(SkiaSharp.SKColors.SteelBlue);
        var jpeg = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 85).ToArray();
        var node = await ContentTicketEndpointsTests.CommitAsync(host, lucia, "photo.jpg", jpeg);
        var text = await ContentTicketEndpointsTests.CommitAsync(host, lucia, "a.txt", "plain"u8.ToArray());
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var process = scope.ServiceProvider.GetRequiredService<ProcessThumbnails>();
            for (var i = 0; i < 20 && await process.RunOnceAsync(CancellationToken.None) != ThumbnailRunOutcome.Idle; i++)
            {
            }
        }
        var url = $"/api/nodes/{node}/thumbnail";
        var ok = await RequestAsync(host, url, lucia.Bearer);
        var answers = new List<(string What, HttpStatusCode Status, HttpResponseMessage Response)>
        {
            ("200", HttpStatusCode.OK, ok),
            ("304", HttpStatusCode.NotModified, await RequestAsync(host, url, lucia.Bearer, ifNoneMatch: ok.Headers.ETag?.Tag)),
            ("bad size", HttpStatusCode.BadRequest, await RequestAsync(host, url + "?size=xl", lucia.Bearer)),
            ("no thumbnail", HttpStatusCode.NotFound, await RequestAsync(host, $"/api/nodes/{text}/thumbnail", lucia.Bearer)),
            ("unknown Node", HttpStatusCode.NotFound, await RequestAsync(host, $"/api/nodes/{Guid.NewGuid()}/thumbnail", lucia.Bearer)),
        };

        foreach (var (what, status, response) in answers)
        {
            Assert.Equal((what, status), (what, response.StatusCode));
            Assert.Equal($"{what}: nosniff", $"{what}: {Header(response, "X-Content-Type-Options")}");
        }
    }
}
