using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests;

/// <summary>Issue 0012 / Q35: ForwardedHeaders off by default; only trusted proxies are honoured; ForwardLimit = 1.</summary>
[Collection("ObservabilityEnvironment")] // some tests set environment variables
public class ForwardedHeadersTests
{
    /// <summary>Sets the connection's remote address from X-Test-Remote (TestServer has none) before the Host pipeline,
    /// and answers GET /__probe after it with the address and scheme the Host sees.</summary>
    private sealed class ProbeFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (context.Request.Headers.TryGetValue("X-Test-Remote", out var remote))
                    context.Connection.RemoteIpAddress = IPAddress.Parse(remote.ToString());
                return nextMiddleware(context);
            });
            next(app);
            app.Run(async context =>
            {
                if (context.Request.Path == "/__probe")
                    await context.Response.WriteAsync($"{context.Connection.RemoteIpAddress}|{context.Request.Scheme}");
                else
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
            });
        };
    }

    private static WebApplicationFactory<Program> Factory(Dictionary<string, string?>? config) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            if (config is not null)
                b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(config));
            b.ConfigureServices(s => s.AddSingleton<IStartupFilter, ProbeFilter>());
        });

    private static async Task<string> Probe(WebApplicationFactory<Program> f, string remote, string forwardedFor, string proto = "https")
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/__probe");
        req.Headers.Add("X-Test-Remote", remote);
        req.Headers.Add("X-Forwarded-For", forwardedFor);
        req.Headers.Add("X-Forwarded-Proto", proto);
        return await (await f.CreateClient().SendAsync(req)).Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task Disabled_by_default_the_header_is_ignored()
    {
        using var f = Factory(null);
        Assert.Equal("10.9.9.9|http", await Probe(f, "10.9.9.9", "203.0.113.9"));
    }

    [Fact]
    public async Task Trusted_proxy_forwards_only_the_entry_it_added_and_the_scheme()
    {
        using var f = Factory(new()
        {
            ["Network:ForwardedHeaders:Enabled"] = "true",
            ["Network:ForwardedHeaders:KnownProxies:0"] = "172.28.0.10",
        });
        // The client spoofed 203.0.113.9; the proxy appended the real client 198.51.100.7. ForwardLimit = 1 keeps the last entry.
        Assert.Equal("198.51.100.7|https", await Probe(f, "172.28.0.10", "203.0.113.9, 198.51.100.7"));
    }

    [Fact]
    public async Task Untrusted_origin_is_ignored_even_when_enabled()
    {
        using var f = Factory(new()
        {
            ["Network:ForwardedHeaders:Enabled"] = "true",
            ["Network:ForwardedHeaders:KnownProxies:0"] = "172.28.0.10",
        });
        Assert.Equal("10.9.9.9|http", await Probe(f, "10.9.9.9", "203.0.113.9"));
    }

    [Fact]
    public async Task Known_networks_are_honoured()
    {
        using var f = Factory(new()
        {
            ["Network:ForwardedHeaders:Enabled"] = "true",
            ["Network:ForwardedHeaders:KnownNetworks:0"] = "172.28.0.0/24",
        });
        Assert.Equal("198.51.100.7|https", await Probe(f, "172.28.0.77", "198.51.100.7"));
    }

    [Fact]
    public void Enabled_without_trusted_proxies_does_not_start()
    {
        using var f = Factory(new() { ["Network:ForwardedHeaders:Enabled"] = "true" });
        var ex = Assert.ThrowsAny<Exception>(() => f.CreateClient());
        var message = string.Join(" | ", Chain(ex).Select(e => e.Message));
        Assert.Contains("KnownProxies", message);
        Assert.Contains("trusted proxies", message);
    }

    private static string StartupFailure(Dictionary<string, string?> config)
    {
        using var f = Factory(config);
        var ex = Assert.ThrowsAny<Exception>(() => f.CreateClient());
        return string.Join(" | ", Chain(ex).Select(e => e.Message));
    }

    [Fact]
    public void The_implicit_ASPNETCORE_FORWARDEDHEADERS_ENABLED_switch_does_not_start()
    {
        using var env = new EnvScope(new() { ["ASPNETCORE_FORWARDEDHEADERS_ENABLED"] = "true" });
        var message = StartupFailure(new());
        Assert.Contains("ASPNETCORE_FORWARDEDHEADERS_ENABLED", message);
        Assert.Contains("Network__ForwardedHeaders__", message);
    }

    [Theory]
    [InlineData("172.28.0")]
    [InlineData("172.28.0.256")]
    [InlineData("not-an-ip")]
    [InlineData("172.28.0.10/24")]
    public void Malformed_known_proxy_does_not_start(string proxy)
    {
        var message = StartupFailure(new() { ["Network:ForwardedHeaders:KnownProxies:0"] = proxy });
        Assert.Contains("KnownProxies", message);
        Assert.Contains(proxy, message);
    }

    [Theory]
    [InlineData("172.28.0.0")]
    [InlineData("172.28.0.0/33")]
    [InlineData("172.28.0/24")]
    [InlineData("abc/24")]
    public void Malformed_known_network_does_not_start(string network)
    {
        var message = StartupFailure(new() { ["Network:ForwardedHeaders:KnownNetworks:0"] = network });
        Assert.Contains("KnownNetworks", message);
        Assert.Contains("CIDR", message);
    }

    private static IEnumerable<Exception> Chain(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
            yield return e;
    }
}
