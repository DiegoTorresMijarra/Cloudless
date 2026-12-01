using DeviceCloud.Host.CommandLine;
using Xunit;

namespace DeviceCloud.Unit.Tests;

/// <summary>Issue 0040: the command-line mode of the Host recognises its commands and rejects bad usage before composing anything.</summary>
public sealed class HostCommandLineTests
{
    private sealed class CapturingOutput : IHostCommandOutput
    {
        public List<string> Results { get; } = [];
        public List<string> Errors { get; } = [];
        public void WriteResult(string text) => Results.Add(text);
        public void WriteError(string text) => Errors.Add(text);
    }

    [Theory]
    [InlineData(new[] { "identity", "recover", "--user", "admin" }, true)]
    [InlineData(new[] { "keyring", "create-certificate" }, true)]
    [InlineData(new[] { "help" }, true)]
    [InlineData(new string[0], false)]
    [InlineData(new[] { "--urls", "http://+:8080" }, false)]
    [InlineData(new[] { "--environment=Development" }, false)]
    public void Only_arguments_that_start_with_a_word_select_the_command_mode(string[] args, bool expected) =>
        Assert.Equal(expected, HostCommandLine.IsCommand(args));

    [Theory]
    [InlineData("identity")]
    [InlineData("identity", "nope")]
    [InlineData("nope", "recover")]
    public async Task An_unknown_command_exits_with_the_usage_code_and_lists_the_commands(params string[] args)
    {
        var output = new CapturingOutput();

        var exit = await HostCommandLine.RunAsync(args, output);

        Assert.Equal(HostCommandLine.UsageError, exit);
        Assert.Empty(output.Results);
        Assert.Contains(output.Errors, e => e.Contains("identity recover --user <nombre>"));
    }

    [Theory]
    [InlineData("identity", "recover")]
    [InlineData("identity", "recover", "--user")]
    [InlineData("identity", "recover", "--user", "admin", "--user", "otro")]
    [InlineData("identity", "recover", "--user", "admin", "--colour", "red")]
    [InlineData("identity", "recover", "admin")]
    [InlineData("identity", "recover", "--user", "admin", "--public-url")]
    public async Task Bad_arguments_of_identity_recover_exit_with_the_usage_code(params string[] args)
    {
        var output = new CapturingOutput();

        var exit = await HostCommandLine.RunAsync(args, output);

        Assert.Equal(HostCommandLine.UsageError, exit);
        Assert.Empty(output.Results);
        Assert.NotEmpty(output.Errors);
    }

    [Fact]
    public async Task Help_lists_the_commands_and_succeeds()
    {
        var output = new CapturingOutput();

        var exit = await HostCommandLine.RunAsync(["help"], output);

        Assert.Equal(0, exit);
        Assert.Contains(output.Results, r => r.Contains("identity recover --user <nombre> [--public-url <url>]"));
    }

    [Fact]
    public async Task Without_a_database_identity_recover_fails_with_a_clear_message()
    {
        var output = new CapturingOutput();

        var exit = await HostCommandLine.RunAsync(["identity", "recover", "--user", "admin"], output,
            builder => builder.Configuration["ConnectionStrings:DeviceCloud"] = "");

        Assert.Equal(HostCommandLine.Failure, exit);
        Assert.Contains(output.Errors, e => e.Contains("ConnectionStrings:DeviceCloud"));
    }
}
