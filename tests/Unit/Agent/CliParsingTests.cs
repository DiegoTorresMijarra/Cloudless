using DeviceCloud.Agent.Pc.Cli;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.Platform;
using Xunit;

namespace DeviceCloud.Unit.Tests.Agent;

/// <summary>Issue 0203: what the CLI says and returns before it touches anything.</summary>
public sealed class CliParsingTests
{
    private sealed class Untouchable : IProcessEnvironment
    {
        public bool IsPrivilegedUser => throw new InvalidOperationException("touched");

        public string MachineId => throw new InvalidOperationException("touched");

        public AgentPaths Paths => throw new InvalidOperationException("touched");

        public void EnterLowPriority() => throw new InvalidOperationException("touched");

        public Task<IAsyncDisposable?> TryAcquireInstanceLockAsync(CancellationToken ct) => throw new InvalidOperationException("touched");
    }

    private readonly StringWriter _out = new();
    private readonly StringWriter _error = new();

    private Task<int> RunAsync(string? key, params string[] args)
    {
        var services = new BackgroundAgentServices(
            new Untouchable(), null!, null!, null!, null!, null!, null!, TimeProvider.System, _ => { });
        return CliApplication.RunAsync(args,
            new CliContext(services, new BackgroundAgentOptions("p", "1.2.3", "linux", "x64"), _out, _error) { SigningPublicKey = key, OpenClientState = _ => throw new InvalidOperationException("touched") });
    }

    [Theory]
    [InlineData("status", "--jsn")]
    [InlineData("run-now", "a", "b")]
    [InlineData("link")]
    [InlineData("startup")]
    [InlineData("startup", "on")]
    [InlineData("link", "https://cloud.casa", "--name")]
    [InlineData("nothing")]
    [InlineData]
    public async Task A_line_that_cannot_be_parsed_exits_with_1_without_touching_anything(params string[] args)
    {
        var exit = await RunAsync(null, args);

        Assert.Equal(CliExit.Usage, exit);
        Assert.Contains("Uso:", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_option_is_named_and_the_help_of_the_order_follows()
    {
        await RunAsync(null, "status", "--jsn");

        Assert.Contains("La opción «--jsn» no existe.", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("devicecloud-agent status", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("--refresh", _error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://cloud.casa")]
    [InlineData("https://user:secret@cloud.casa")]
    [InlineData("https://cloud.casa/#x")]
    [InlineData("cloud.casa")]
    public async Task A_link_url_that_is_not_safe_exits_with_1_before_anything(string url)
    {
        var exit = await RunAsync(null, "link", url);

        Assert.Equal(CliExit.Usage, exit);
        Assert.Contains("https", _error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("secret", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_help_is_in_Spanish_and_lists_every_order()
    {
        var exit = await RunAsync(null, "--help");

        Assert.Equal(CliExit.Ok, exit);
        var help = _out.ToString();
        Assert.All(["Uso:", "Órdenes:", "link", "status", "run-now", "startup", "version"],
            part => Assert.Contains(part, help, StringComparison.Ordinal));
        Assert.DoesNotContain("Usage", help, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("RWQ-test-key", "RWQ-test-key")]
    [InlineData(null, "no tiene clave de firma")]
    public async Task Version_shows_version_platform_and_signing_key(string? key, string expected)
    {
        var exit = await RunAsync(key, "version");

        Assert.Equal(CliExit.Ok, exit);
        Assert.Contains("1.2.3", _out.ToString(), StringComparison.Ordinal);
        Assert.Contains("linux-x64", _out.ToString(), StringComparison.Ordinal);
        Assert.Contains(expected, _out.ToString(), StringComparison.Ordinal);
    }
}
