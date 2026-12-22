using System.Net;
using DeviceCloud.Integration.Tests.Identity;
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
        var database = $"redact_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var capture = new CapturingProcessor();
        var original = Console.Out;
        var console = TextWriter.Synchronized(new StringWriter());
        Console.SetOut(console);
        try
        {
            var secrets = new List<string>();
            await using (var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
                settings: new Dictionary<string, string>
                {
                    ["Identity:RateLimitPerMinute"] = "1000",
                    ["Logging:LogLevel:Default"] = "Trace",
                    ["Logging:LogLevel:Microsoft.AspNetCore"] = "Trace",
                },
                configureServices: s => s.AddOpenTelemetry().WithTracing(t => t.AddProcessor(capture))))
            {
                var invented = new string('Q', 43);
                var client = host.SecureClient();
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
            }

            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!console.ToString()!.Contains("/api/content/") && DateTime.UtcNow < deadline)
                await Task.Delay(50);

            var logs = console.ToString()!;
            var traces = string.Join("\n", capture.Dumps);
            Assert.Contains("/api/content/", logs); // otherwise the absence of the ticket proves nothing
            Assert.Contains("/api/content/", traces);
            Assert.All(secrets, secret =>
            {
                Assert.DoesNotContain(secret, logs);
                Assert.DoesNotContain(secret, traces);
            });
        }
        finally
        {
            Console.SetOut(original);
        }
    }
}
