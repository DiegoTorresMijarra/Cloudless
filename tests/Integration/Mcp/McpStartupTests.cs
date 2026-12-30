using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace DeviceCloud.Integration.Tests.Mcp;

/// <summary>Issue 0264: the body limit must hold the largest inline write. It needs no database.</summary>
public sealed class McpStartupTests
{
    private const int MiB = 1024 * 1024;

    private static WebApplicationFactory<Program> Host(long body, long write) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Mcp:MaxRequestBodyBytes", body.ToString());
            b.UseSetting("Mcp:WriteFile:MaxBytes", write.ToString());
        });

    [Fact]
    public async Task A_body_limit_that_cannot_hold_the_largest_write_stops_the_host_naming_both_settings()
    {
        await using var factory = Host(16 * MiB, 12 * MiB);

        var errors = await HostStartupFailure.OfAsync(factory);

        var message = string.Join(" | ", errors.Select(e => e.Message));
        Assert.Contains("invalid_configuration", message);
        Assert.Contains("Mcp:MaxRequestBodyBytes", message);
        Assert.Contains("Mcp:WriteFile:MaxBytes", message);
    }

    [Fact]
    public async Task The_default_body_limit_holds_the_default_write_and_the_host_starts()
    {
        await using var factory = Host(16 * MiB, 10 * MiB);

        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/health");

        Assert.True(response.IsSuccessStatusCode);
    }

    [Theory]
    [InlineData("Mcp:ReadText:MaxBytes", 64 * 1024 - 1)]
    [InlineData("Mcp:ReadText:MaxBytes", 8 * MiB + 1)]
    [InlineData("Mcp:ReadText:MaxBytesPerHourPerCredential", MiB - 1)]
    [InlineData("Mcp:ReadText:MaxBytesPerHourPerCredential", 1024L * MiB + 1)]
    public async Task A_read_text_setting_out_of_range_stops_the_host_naming_it(string setting, long value)
    {
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting(setting, value.ToString()));

        var errors = await HostStartupFailure.OfAsync(factory);

        var message = string.Join(" | ", errors.Select(e => e.Message));
        Assert.Contains("invalid_configuration", message);
        Assert.Contains($"{setting} must be", message);
    }

    [Fact]
    public async Task A_read_budget_smaller_than_one_read_stops_the_host_naming_both_settings()
    {
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b
            .UseSetting("Mcp:ReadText:MaxBytes", (2 * MiB).ToString())
            .UseSetting("Mcp:ReadText:MaxBytesPerHourPerCredential", (2 * MiB - 1).ToString()));

        var errors = await HostStartupFailure.OfAsync(factory);

        var message = string.Join(" | ", errors.Select(e => e.Message));
        Assert.Contains("invalid_configuration: Mcp:ReadText:MaxBytesPerHourPerCredential", message);
        Assert.Contains("Mcp:ReadText:MaxBytes.", message);
    }
}
