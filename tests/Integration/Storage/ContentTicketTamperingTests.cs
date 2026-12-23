using System.Net;
using DeviceCloud.Integration.Tests.Identity;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0175: what a ticket does not give. A ticket with one character changed is an invented one, changing the URL around it never reaches another
/// Node, and revoking the Session from another one ends it. Expiry, logout and lost access are in <see cref="ContentTicketEndpointsTests"/>.
/// </summary>
public sealed class ContentTicketTamperingTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";

    private async Task<OidcTestHost> StartAsync()
    {
        var database = $"tamper_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
    }

    private static Task<HttpResponseMessage> GetAsync(OidcTestHost host, string url) => host.SecureClient().GetAsync(url);

    private static async Task<string> UrlAsync(OidcTestHost host, string bearer, string route, object? body)
    {
        var response = await SendAsync(host, HttpMethod.Post, route, body, bearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("url").GetString()!;
    }

    private static async Task AssertInvalidAsync(string what, HttpResponseMessage response)
    {
        Assert.Equal($"{what}: 404", $"{what}: {(int)response.StatusCode}");
        Assert.Equal("content_ticket_invalid", (await JsonAsync(response)).GetProperty("code").GetString());
    }

    // Escenario: un ticket con un carácter cambiado
    [Fact]
    public async Task A_ticket_with_one_changed_character_is_404_content_ticket_invalid()
    {
        await using var host = await StartAsync();
        var lucia = await ContentTicketEndpointsTests.LuciaAsync(host);
        var node = await ContentTicketEndpointsTests.CommitAsync(host, lucia, "a.png", ContentTicketEndpointsTests.Png(100));
        var url = await UrlAsync(host, lucia.Bearer, $"/api/nodes/{node}/content-tickets", new { disposition = "inline" });
        var ticket = url["/api/content/".Length..];

        // The first, a middle one, and every other value of the last one: a base64url string of 32 bytes has spare bits there.
        var tampered = new[] { 0, ticket.Length / 2 }
            .Select(i => (Index: i, Value: ticket[i] == 'A' ? 'B' : 'A'))
            .Concat(Alphabet.Where(c => c != ticket[^1]).Select(c => (Index: ticket.Length - 1, Value: c)));
        foreach (var (index, value) in tampered)
        {
            var changed = ticket[..index] + value + ticket[(index + 1)..];
            await AssertInvalidAsync($"position {index} = {value}", await GetAsync(host, $"/api/content/{changed}"));
        }
        await AssertInvalidAsync("one character less", await GetAsync(host, $"/api/content/{ticket[..^1]}"));
        await AssertInvalidAsync("one character more", await GetAsync(host, url + "A"));
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(host, url)).StatusCode);
    }

    // Escenario: cambiar la URL no sirve otro Nodo
    [Fact]
    public async Task Changing_the_URL_around_a_ticket_never_serves_another_Node()
    {
        await using var host = await StartAsync();
        var lucia = await ContentTicketEndpointsTests.LuciaAsync(host);
        var mine = ContentTicketEndpointsTests.Png(100);
        var node = await ContentTicketEndpointsTests.CommitAsync(host, lucia, "a.png", mine);
        var other = await ContentTicketEndpointsTests.CommitAsync(host, lucia, "b.png", ContentTicketEndpointsTests.Png(200, seed: 7));
        var url = await UrlAsync(host, lucia.Bearer, $"/api/nodes/{node}/content-tickets", new { disposition = "inline" });
        var ticket = url["/api/content/".Length..];

        var withQuery = await GetAsync(host, $"{url}?nodeId={other}&id={other}&versionId={Guid.NewGuid()}&disposition=attachment");
        Assert.Equal(HttpStatusCode.OK, withQuery.StatusCode);
        Assert.Equal(mine, await withQuery.Content.ReadAsByteArrayAsync());
        Assert.Equal("inline", withQuery.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(host, $"{url}/{other}")).StatusCode);
        // A ticket is not a credential of the routes of a Node.
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(host, $"/api/nodes/{other}/content?ticket={ticket}")).StatusCode);
        var asBearer = await SendAsync(host, HttpMethod.Get, $"/api/nodes/{other}/content", null, ticket);
        Assert.Equal(HttpStatusCode.Unauthorized, asBearer.StatusCode);
    }

    // Escenario: el ticket no sobrevive a la revocación de la Sesión
    [Fact]
    public async Task Revoking_the_Session_from_another_one_ends_its_content_and_ZIP_tickets()
    {
        await using var host = await StartAsync();
        var lucia = await ContentTicketEndpointsTests.LuciaAsync(host); // lucia.Bearer: the Session that is revoked
        var keeper = await LoginAsync(host, "lucia");
        var node = await ContentTicketEndpointsTests.CommitAsync(host, lucia, "a.png", ContentTicketEndpointsTests.Png(100));
        var content = await UrlAsync(host, lucia.Bearer, $"/api/nodes/{node}/content-tickets", new { disposition = "inline" });
        var zip = await UrlAsync(host, lucia.Bearer, $"/api/nodes/{lucia.Root}/zip-tickets", null);
        var kept = await UrlAsync(host, keeper, $"/api/nodes/{node}/content-tickets", new { disposition = "inline" });
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(host, content)).StatusCode);

        var list = await JsonAsync(await SendAsync(host, HttpMethod.Get, "/api/me/sessions", null, lucia.Bearer));
        var revoked = list.EnumerateArray().Single(s => s.GetProperty("current").GetBoolean()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(host, HttpMethod.Delete, $"/api/me/sessions/{revoked}", null, keeper)).StatusCode);

        await AssertInvalidAsync("content ticket", await GetAsync(host, content));
        await AssertInvalidAsync("ZIP ticket", await GetAsync(host, zip));
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(host, kept)).StatusCode);
    }
}
