using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IdentityUserId = DeviceCloud.Identity.Domain.UserId;
using IdentityTokenScope = DeviceCloud.Identity.Domain.TokenScope;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0141 (storage.md 12.4): content tickets and safe headers with the real Host, PostgreSQL and the file system Blob store (ADR-0017,
/// integration layer).
/// </summary>
public sealed class ContentTicketEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Sandbox = "default-src 'none'; frame-ancestors 'self'; sandbox";
    private const string NoSandbox = "default-src 'none'; frame-ancestors 'self'";

    private static readonly DateTimeOffset T09 = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private sealed class AdjustableClock : TimeProvider
    {
        private TimeSpan _offset;
        public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + _offset;
        public void Advance(TimeSpan by) => _offset += by;
    }

    private async Task<OidcTestHost> StartAsync(TimeProvider? clock = null)
    {
        var database = $"ticket_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" }, clock: clock);
    }

    internal sealed record Lucia(string Bearer, Guid Root, Guid User);

    internal static async Task<Lucia> LuciaAsync(OidcTestHost host)
    {
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        var created = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Lucía", ownerUserId = lucia.Value }, await LoginAsync(host, "root"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return new Lucia(await LoginAsync(host, "lucia"), (await JsonAsync(created)).GetProperty("rootNodeId").GetGuid(), lucia.Value);
    }

    internal static async Task<Guid> CommitAsync(OidcTestHost host, Lucia lucia, string name, byte[] content, DateTimeOffset? sourceMTime = null)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var ingestion = scope.ServiceProvider.GetRequiredService<IStorageIngestion>();
        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        Assert.True(await ingestion.StoreBlobAsync(hash, new MemoryStream(content), content.Length, default) is BlobStoreResult.Stored or BlobStoreResult.AlreadyPresent);
        var principal = new CurrentPrincipal(DeviceCloud.Identity.Contracts.PrincipalType.User, lucia.User, lucia.User, DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);
        var result = await ingestion.CommitVersionAsync(principal, new CommitVersionRequest(lucia.Root, name, hash, content.Length, sourceMTime ?? T09, null), default);
        return Assert.IsType<CommitVersionResult.Created>(result).NodeId;
    }

    private static byte[] With(byte[] head, int length, int seed = 1)
    {
        var bytes = new byte[Math.Max(length, head.Length)];
        new Random(seed).NextBytes(bytes);
        head.CopyTo(bytes, 0);
        return bytes;
    }

    private static byte[] Mp4(int length) => With([0, 0, 0, 0x20, .. "ftypisom"u8], length);

    internal static byte[] Png(int length, int seed = 2) => With([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], length, seed);

    private static Task<HttpResponseMessage> PostAsync(OidcTestHost host, string? bearer, Guid node, object? body) =>
        SendAsync(host, HttpMethod.Post, $"/api/nodes/{node}/content-tickets", body, bearer);

    private sealed record Ticket(string Url, string Disposition, string ContentType, DateTimeOffset ExpiresAt);

    private static async Task<Ticket> TicketAsync(OidcTestHost host, string bearer, Guid node, string disposition, Guid? versionId = null)
    {
        var response = await PostAsync(host, bearer, node, new { versionId, disposition });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await JsonAsync(response);
        return new Ticket(body.GetProperty("url").GetString()!, body.GetProperty("disposition").GetString()!,
            body.GetProperty("contentType").GetString()!, body.GetProperty("expiresAt").GetDateTimeOffset());
    }

    /// <summary>The GET or HEAD a browser does: no <c>Authorization</c>.</summary>
    private static async Task<HttpResponseMessage> UseAsync(OidcTestHost host, string url, string? range = null, bool head = false, string? ifRange = null)
    {
        var request = new HttpRequestMessage(head ? HttpMethod.Head : HttpMethod.Get, url);
        if (range is not null)
            request.Headers.TryAddWithoutValidation("Range", range);
        if (ifRange is not null)
            request.Headers.TryAddWithoutValidation("If-Range", ifRange);
        return await host.SecureClient().SendAsync(request);
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values) ? string.Join(",", values) : null;

    private static void AssertSecurityHeaders(HttpResponseMessage response, string csp = Sandbox)
    {
        Assert.Equal("nosniff", Header(response, "X-Content-Type-Options"));
        Assert.Equal("same-origin", Header(response, "Cross-Origin-Resource-Policy"));
        Assert.Equal("no-referrer", Header(response, "Referrer-Policy"));
        Assert.Contains("no-store", Header(response, "Cache-Control"));
        Assert.Contains("private", Header(response, "Cache-Control"));
        Assert.Equal(csp, Header(response, "Content-Security-Policy"));
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString()!;

    private static async Task AssertInvalidAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("content_ticket_invalid", await CodeAsync(response));
    }

    private static async Task<List<(string Action, string Outcome)>> AuditAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync();
        return entries.Select(e => (e.Action, JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("outcome").GetString()!)).ToList();
    }

    // Escenario: reproducir un vídeo por rangos
    [Fact]
    public async Task An_MP4_of_50_MB_is_played_by_ranges_with_the_ticket_and_no_Authorization()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var content = Mp4(50 * 1024 * 1024);
        var node = await CommitAsync(host, lucia, "video.mp4", content);

        var ticket = await TicketAsync(host, lucia.Bearer, node, "inline");
        var response = await UseAsync(host, ticket.Url, "bytes=0-1048575");
        var again = await UseAsync(host, ticket.Url, "bytes=1048576-");

        Assert.Matches("^/api/content/[A-Za-z0-9_-]{43}$", ticket.Url);
        Assert.Equal(("inline", "video/mp4"), (ticket.Disposition, ticket.ContentType));
        Assert.InRange(ticket.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(59), DateTimeOffset.UtcNow.AddMinutes(61));
        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal("video/mp4", response.Content.Headers.ContentType!.ToString());
        Assert.Equal("inline", response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal($"bytes 0-1048575/{content.Length}", Header(response, "Content-Range"));
        Assert.Equal(content.AsSpan(0, 1048576).ToArray(), await response.Content.ReadAsByteArrayAsync());
        AssertSecurityHeaders(response);
        Assert.Equal(HttpStatusCode.PartialContent, again.StatusCode);
    }

    [Fact]
    public async Task HEAD_and_416_carry_the_headers_and_If_Range_is_honoured()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var content = Mp4(5000);
        var node = await CommitAsync(host, lucia, "video.mp4", content);
        var url = (await TicketAsync(host, lucia.Bearer, node, "inline")).Url;
        var etag = $"\"{Convert.ToHexStringLower(SHA256.HashData(content))}\"";

        var head = await UseAsync(host, url, head: true);
        var unsatisfiable = await UseAsync(host, url, "bytes=9000-");
        var matching = await UseAsync(host, url, "bytes=10-19", ifRange: etag);
        var stale = await UseAsync(host, url, "bytes=10-19", ifRange: "\"other\"");
        var several = await UseAsync(host, url, "bytes=0-1,3-4");

        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Equal(content.Length, head.Content.Headers.ContentLength);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync());
        Assert.Equal(etag, head.Headers.ETag!.Tag);
        Assert.Equal("video/mp4", head.Content.Headers.ContentType!.ToString());
        AssertSecurityHeaders(head);
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, unsatisfiable.StatusCode);
        Assert.Equal($"bytes */{content.Length}", Header(unsatisfiable, "Content-Range"));
        Assert.Equal("inline", unsatisfiable.Content.Headers.ContentDisposition!.DispositionType);
        AssertSecurityHeaders(unsatisfiable);
        Assert.Equal(HttpStatusCode.PartialContent, matching.StatusCode);
        Assert.Equal(content.AsSpan(10, 10).ToArray(), await matching.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.OK, stale.StatusCode);
        Assert.Equal(content, await stale.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.OK, several.StatusCode);
    }

    // Escenario: un HTML subido como foto.jpg no se ejecuta; escenario: SVG
    [Theory]
    [InlineData("foto.jpg", "<!DOCTYPE html><script>alert(document.cookie)</script>")]
    [InlineData("logo.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>")]
    public async Task HTML_and_SVG_are_only_downloaded_even_when_inline_is_asked(string name, string text)
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var node = await CommitAsync(host, lucia, name, Encoding.UTF8.GetBytes(text));

        var ticket = await TicketAsync(host, lucia.Bearer, node, "inline");
        var response = await UseAsync(host, ticket.Url);

        Assert.Equal(("attachment", "application/octet-stream"), (ticket.Disposition, ticket.ContentType));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/octet-stream", response.Content.Headers.ContentType!.ToString());
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        AssertSecurityHeaders(response);
    }

    [Fact]
    public async Task HTML_behind_an_image_signature_is_served_as_that_image_never_as_HTML()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var node = await CommitAsync(host, lucia, "trampa.html", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. "<html><script>alert(1)</script>"u8]);

        var response = await UseAsync(host, (await TicketAsync(host, lucia.Bearer, node, "inline")).Url);

        Assert.Equal("image/png", response.Content.Headers.ContentType!.ToString());
        AssertSecurityHeaders(response);
    }

    // Escenario: el nombre del fichero no puede inyectar cabeceras
    [Fact]
    public async Task The_name_is_ASCII_without_separators_and_the_original_only_in_filename_star()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var node = await CommitAsync(host, lucia, "a\"; x=\"b.pdf", Encoding.ASCII.GetBytes("%PDF-1.7\n"));

        var response = await UseAsync(host, (await TicketAsync(host, lucia.Bearer, node, "inline")).Url);

        Assert.Equal("inline; filename=\"a__ x=_b.pdf\"; filename*=UTF-8''a%22%3B%20x%3D%22b.pdf", Header(response, "Content-Disposition"));
        Assert.Equal("application/pdf", response.Content.Headers.ContentType!.ToString());
        // The inline PDF is the only answer without sandbox: the viewer of the browser needs it.
        AssertSecurityHeaders(response, NoSandbox);
    }

    [Fact]
    public async Task A_PDF_downloaded_as_attachment_keeps_the_sandbox()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var node = await CommitAsync(host, lucia, "a.pdf", Encoding.ASCII.GetBytes("%PDF-1.7\n"));

        var response = await UseAsync(host, (await TicketAsync(host, lucia.Bearer, node, "attachment")).Url);

        AssertSecurityHeaders(response);
    }

    // Escenario: un ticket attachment es de un solo uso
    [Fact]
    public async Task An_attachment_ticket_serves_one_GET_and_HEAD_does_not_consume_it()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var content = Png(2000);
        var node = await CommitAsync(host, lucia, "a.png", content);
        var url = (await TicketAsync(host, lucia.Bearer, node, "attachment")).Url;

        var head = await UseAsync(host, url, head: true);
        var get = await UseAsync(host, url);
        var second = await UseAsync(host, url);

        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Equal(content, await get.Content.ReadAsByteArrayAsync());
        await AssertInvalidAsync(second);
        await AssertInvalidAsync(await UseAsync(host, url, head: false));
    }

    [Fact]
    public async Task A_416_also_consumes_the_attachment_ticket()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var node = await CommitAsync(host, lucia, "a.png", Png(100));
        var url = (await TicketAsync(host, lucia.Bearer, node, "attachment")).Url;

        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, (await UseAsync(host, url, "bytes=500-")).StatusCode);

        await AssertInvalidAsync(await UseAsync(host, url));
    }

    [Fact]
    public async Task Of_simultaneous_GETs_of_an_attachment_ticket_only_one_gets_the_content()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var node = await CommitAsync(host, lucia, "a.png", Png(200_000));

        for (var round = 0; round < 5; round++)
        {
            var url = (await TicketAsync(host, lucia.Bearer, node, "attachment")).Url;
            var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => UseAsync(host, url))));

            Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
            Assert.Equal(5, responses.Count(r => r.StatusCode == HttpStatusCode.NotFound));
        }
    }

    // Escenarios: attachment sin usar, caducidad por inactividad, vida máxima
    [Fact]
    public async Task Tickets_expire_and_answer_exactly_as_an_invented_one()
    {
        var clock = new AdjustableClock();
        await using var host = await StartAsync(clock);
        var lucia = await LuciaAsync(host);
        var node = await CommitAsync(host, lucia, "a.png", Png(100));
        var attachment = (await TicketAsync(host, lucia.Bearer, node, "attachment")).Url;
        var idle = (await TicketAsync(host, lucia.Bearer, node, "inline")).Url;
        var busy = (await TicketAsync(host, lucia.Bearer, node, "inline")).Url;

        clock.Advance(TimeSpan.FromSeconds(61));
        var unused = await UseAsync(host, attachment);
        Assert.Equal(HttpStatusCode.OK, (await UseAsync(host, busy)).StatusCode);
        for (var i = 0; i < 6; i++)
        {
            clock.Advance(TimeSpan.FromMinutes(9));
            Assert.Equal(HttpStatusCode.OK, (await UseAsync(host, busy)).StatusCode);
        }
        var idled = await UseAsync(host, idle);
        clock.Advance(TimeSpan.FromMinutes(7));
        var old = await UseAsync(host, busy);
        var invented = await UseAsync(host, "/api/content/" + new string('A', 43));

        var expected = await invented.Content.ReadAsStringAsync();
        foreach (var response in new[] { unused, idled, old, invented })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(expected, await response.Content.ReadAsStringAsync());
        }
        Assert.Equal("content_ticket_invalid", await CodeAsync(invented));
    }

    // Escenario: cerrar la sesión invalida los tickets
    [Fact]
    public async Task Closing_the_Session_invalidates_its_tickets()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var node = await CommitAsync(host, lucia, "a.png", Png(100));
        var url = (await TicketAsync(host, lucia.Bearer, node, "inline")).Url;
        var other = (await TicketAsync(host, await LoginAsync(host, "lucia"), node, "inline")).Url;
        Assert.Equal(HttpStatusCode.OK, (await UseAsync(host, url)).StatusCode);

        var logout = await SendAsync(host, HttpMethod.Post, "/api/auth/logout", null, lucia.Bearer);
        Assert.True(logout.IsSuccessStatusCode);

        await AssertInvalidAsync(await UseAsync(host, url));
        Assert.Equal(HttpStatusCode.OK, (await UseAsync(host, other)).StatusCode);
    }

    // Escenario: perder el permiso a mitad de una reproducción
    [Fact]
    public async Task Removing_the_ACE_cuts_the_playback_and_is_audited()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var pablo = await SeedUserAsync(host, "pablo", IdentityRole.User);
        var node = await CommitAsync(host, lucia, "video.mp4", Mp4(5000));
        var ace = $"/api/nodes/{node}/acl/entries/user/{pablo.Value}";
        Assert.True((await SendAsync(host, HttpMethod.Put, ace, new { allow = new[] { "read" }, deny = Array.Empty<string>() }, lucia.Bearer)).IsSuccessStatusCode);
        var url = (await TicketAsync(host, await LoginAsync(host, "pablo"), node, "inline")).Url;
        Assert.Equal(HttpStatusCode.PartialContent, (await UseAsync(host, url, "bytes=0-99")).StatusCode);

        Assert.True((await SendAsync(host, HttpMethod.Delete, ace, null, lucia.Bearer)).IsSuccessStatusCode);

        await AssertInvalidAsync(await UseAsync(host, url, "bytes=100-199"));
        Assert.Contains(await AuditAsync(host), a => a is { Action: "storage.access.denied", Outcome: "Denied" });
    }

    [Fact]
    public async Task A_ticket_of_a_Version_that_stops_being_current_asks_for_history()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var pablo = await SeedUserAsync(host, "pablo", IdentityRole.User);
        var node = await CommitAsync(host, lucia, "a.png", Png(100, 3));
        Assert.True((await SendAsync(host, HttpMethod.Put, $"/api/nodes/{node}/acl/entries/user/{pablo.Value}",
            new { allow = new[] { "read" }, deny = Array.Empty<string>() }, lucia.Bearer)).IsSuccessStatusCode);
        var url = (await TicketAsync(host, await LoginAsync(host, "pablo"), node, "inline")).Url;
        var owner = (await TicketAsync(host, lucia.Bearer, node, "inline")).Url;

        await CommitAsync(host, lucia, "a.png", Png(100, 4), T09.AddHours(1));

        await AssertInvalidAsync(await UseAsync(host, url));
        var old = await UseAsync(host, owner);
        Assert.Equal(Png(100, 3), await old.Content.ReadAsByteArrayAsync()); // the ticket keeps its Version; the owner has history
    }

    // Escenario: el ticket no sale con un Token
    [Fact]
    public async Task A_Token_cannot_ask_for_a_ticket()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var node = await CommitAsync(host, lucia, "a.png", Png(100));
        string secret;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var generated = scope.ServiceProvider.GetRequiredService<ISecretGenerator>().NewToken(TokenKind.ApiKey);
            var now = DateTimeOffset.UtcNow;
            await scope.ServiceProvider.GetRequiredService<ITokenStore>().AddAsync(
                Token.Issue(TokenId.New(), new IdentityUserId(lucia.User), TokenKind.ApiKey, "alcance", generated.Prefix, generated.Hash,
                    IdentityTokenScope.Create([lucia.Root], ["read"]), now, now.AddDays(30), TimeSpan.FromDays(365)), CancellationToken.None);
            secret = generated.Secret;
        }

        var response = await PostAsync(host, secret, node, new { disposition = "inline" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("interactive_session_required", await CodeAsync(response));
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(host, null, node, new { disposition = "inline" })).StatusCode);
    }

    [Fact]
    public async Task The_POST_rejects_bad_input_with_the_existing_codes()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var node = await CommitAsync(host, lucia, "a.png", Png(100, 5));
        var other = await CommitAsync(host, lucia, "b.png", Png(100, 6));
        Guid foreign;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
            foreign = (await scope.ServiceProvider.GetRequiredService<DeviceCloud.Storage.Application.Ports.IFileVersionRepository>()
                .GetCurrentAsync(new DeviceCloud.Storage.Domain.NodeId(other), default))!.Id.Value;
        await SeedUserAsync(host, "pablo", IdentityRole.User);

        async Task Expect(HttpStatusCode status, string code, string bearer, Guid id, object? body)
        {
            var response = await PostAsync(host, bearer, id, body);
            Assert.Equal((status, code), (response.StatusCode, await CodeAsync(response)));
        }

        await Expect(HttpStatusCode.BadRequest, "invalid_request", lucia.Bearer, node, new { });
        await Expect(HttpStatusCode.BadRequest, "invalid_request", lucia.Bearer, node, new { disposition = "Inline" });
        await Expect(HttpStatusCode.BadRequest, "invalid_request", lucia.Bearer, node, new { disposition = "download" });
        await Expect(HttpStatusCode.BadRequest, "invalid_request", lucia.Bearer, node, null);
        await Expect(HttpStatusCode.NotFound, "version_not_found", lucia.Bearer, node, new { disposition = "inline", versionId = foreign });
        await Expect(HttpStatusCode.NotFound, "node_not_found", lucia.Bearer, Guid.NewGuid(), new { disposition = "inline" });
        await Expect(HttpStatusCode.NotFound, "node_not_found", await LoginAsync(host, "pablo"), node, new { disposition = "inline" });
        await Expect(HttpStatusCode.BadRequest, "not_a_file", lucia.Bearer, lucia.Root, new { disposition = "inline" });
    }

    [Fact]
    public async Task GET_content_and_the_416_of_GET_content_carry_the_same_headers()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var node = await CommitAsync(host, lucia, "a.pdf", Encoding.ASCII.GetBytes("%PDF-1.7\n"));

        async Task<HttpResponseMessage> Get(string? range)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, $"/api/nodes/{node}/content");
            request.Headers.Authorization = new("Bearer", lucia.Bearer);
            if (range is not null)
                request.Headers.TryAddWithoutValidation("Range", range);
            return await host.SecureClient().SendAsync(request);
        }

        var whole = await Get(null);
        var part = await Get("bytes=0-3");
        var unsatisfiable = await Get("bytes=900-");

        foreach (var response in new[] { whole, part, unsatisfiable })
        {
            AssertSecurityHeaders(response);
            Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        }
        Assert.Equal("application/octet-stream", whole.Content.Headers.ContentType!.ToString());
    }
}
