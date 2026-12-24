using DeviceCloud.Agent.Pc;
using Xunit;

namespace DeviceCloud.Unit.Tests.Agent;

public class LaunchModeTests
{
    [Theory]
    [InlineData("run", "--background")]
    [InlineData("run", "--background", "--extra")]
    public void Run_background_starts_the_background_process(params string[] args) =>
        Assert.Equal(LaunchMode.Background, LaunchModes.Parse(args));

    [Theory]
    [InlineData]
    [InlineData("run")]
    [InlineData("--background")]
    [InlineData("status")]
    public void Anything_else_is_the_command_line(params string[] args) =>
        Assert.Equal(LaunchMode.Cli, LaunchModes.Parse(args));
}
