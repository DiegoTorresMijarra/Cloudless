using System.Net;
using System.Security.Cryptography;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Domain;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Trace;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0141: the ticket is a secret that travels in the path, so it must not reach the console log nor the traces. The console and the spans are the
/// real ones of the Host (redaction of issue 0011). It redirects <see cref="Console.Out"/>, so it never runs in parallel.
/// </summary>
[Collection("ObservabilityEnvironment")]
public sealed class ContentTicketRedactionTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    [Fact]
    public async Task The_ticket_appears_neither_in_the_logs_nor_in_the_traces()
    {
        var secrets = new List<string>();
        var (logs, spans) = await CaptureAsync(async (host, client) =>
        {
            var invented = new string('Q', 43);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/content/{invented}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, $"/api/content/{invented}"))).StatusCode);
            secrets.Add(invented);
            var lucia = await ContentTicketEndpointsTests.LuciaAsync(host);
            var node = await ContentTicketEndpointsTests.CommitAsync(host, lucia, "a.png", ContentTicketEndpointsTests.Png(100));
            var issued = await SendAsync(host, HttpMethod.Post, $"/api/nodes/{node}/content-tickets", new { disposition = "inline" }, lucia.Bearer);
            Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
            var url = (await JsonAsync(issued)).GetProperty("url").GetString()!;
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url)).StatusCode);
            var unsatisfiable = new HttpRequestMessage(HttpMethod.Get, url);
            unsatisfiable.Headers.TryAddWithoutValidation("Range", "bytes=900-");
            Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, (await client.SendAsync(unsatisfiable)).StatusCode);
            secrets.Add(url["/api/content/".Length..]);
        });

        var traces = string.Join("\n", spans);
        Assert.Contains("/api/content/", logs); // otherwise the absence of the ticket proves nothing
        Assert.Contains("/api/content/", traces);
        Assert.All(secrets, secret =>
        {
            Assert.DoesNotContain(secret, logs);
            Assert.DoesNotContain(secret, traces);
        });
    }

    // Issue 0175: the answers that fail are the ones somebody investigates, so their logs and spans must not carry the ticket either.
    [Fact]
    public async Task The_ticket_does_not_appear_when_the_request_for_it_fails_either()
    {
        var secrets = new List<string>();
        var requests = 0;
        var (logs, traces) = await CaptureAsync(async (host, client) =>
        {
            var lucia = await ContentTicketEndpointsTests.LuciaAsync(host);
            var bytes = ContentTicketEndpointsTests.Png(100);
            var node = await ContentTicketEndpointsTests.CommitAsync(host, lucia, "a.png", bytes);
            async Task<string> IssueAsync(string route, object? body)
            {
                var issued = await SendAsync(host, HttpMethod.Post, route, body, lucia.Bearer);
                Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
                var url = (await JsonAsync(issued)).GetProperty("url").GetString()!;
                secrets.Add(url["/api/content/".Length..]);
                return url;
            }
            async Task SendOneAsync(HttpMethod method, string url, HttpStatusCode? expected)
            {
                var response = await client.SendAsync(new HttpRequestMessage(method, url));
                if (expected is { } status)
                    Assert.Equal(status, response.StatusCode);
                else
                    Assert.False(response.IsSuccessStatusCode, $"{method}: {response.StatusCode}");
                requests++;
            }

            var content = await IssueAsync($"/api/nodes/{node}/content-tickets", new { disposition = "inline" });
            var zip = await IssueAsync($"/api/nodes/{lucia.Root}/zip-tickets", null);
            await SendOneAsync(HttpMethod.Get, content + "/extra", HttpStatusCode.NotFound);
            await SendOneAsync(HttpMethod.Get, content + "A?download=1", HttpStatusCode.NotFound);
            await SendOneAsync(HttpMethod.Post, content, null);
            await SendOneAsync(HttpMethod.Get, zip, HttpStatusCode.OK);
            await host.Factory.Services.GetRequiredService<IBlobStore>().DeleteAsync(new BlobHash(Convert.ToHexStringLower(SHA256.HashData(bytes))), default);
            await SendOneAsync(HttpMethod.Get, content, HttpStatusCode.InternalServerError);
            await SendOneAsync(HttpMethod.Get, zip, null); // cut, or an error: the Blob is gone
            Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(host, HttpMethod.Post, "/api/auth/logout", null, lucia.Bearer)).StatusCode);
            await SendOneAsync(HttpMethod.Get, content, HttpStatusCode.NotFound);
        });

        Assert.Contains("/api/content/", logs);
        Assert.True(traces.Count(t => t.Contains("/api/content/")) >= requests, $"{requests} requests, spans:\n{string.Join("\n", traces)}");
        Assert.All(secrets, secret =>
        {
            Assert.DoesNotContain(secret, logs);
            Assert.DoesNotContain(secret, string.Join("\n", traces));
        });
    }

    /// <summary>Runs <paramref name="act"/> against a Host and returns what it wrote to the console and the spans it finished.</summary>
    private async Task<(string Logs, List<string> Traces)> CaptureAsync(Func<OidcTestHost, HttpClient, Task> act)
    {
        var database = $"redact_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var capture = new CapturingProcessor();
        var original = Console.Out;
        var written = new StringWriter();
        Console.SetOut(TextWriter.Synchronized(written));
        try
        {
            await using (var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
                settings: new Dictionary<string, string>
                {
                    ["Identity:RateLimitPerMinute"] = "1000",
                    ["Logging:LogLevel:Default"] = "Trace",
                    ["Logging:LogLevel:Microsoft.AspNetCore"] = "Trace",
                },
                configureServices: s => s.AddOpenTelemetry().WithTracing(t => t.AddProcessor(capture))))
            {
                await act(host, host.SecureClient());
            }

            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!written.ToString().Contains("/api/content/") && DateTime.UtcNow < deadline)
                await Task.Delay(50);
            return (written.ToString(), capture.Dumps.ToList());
        }
        finally
        {
            Console.SetOut(original);
        }
    }
}
