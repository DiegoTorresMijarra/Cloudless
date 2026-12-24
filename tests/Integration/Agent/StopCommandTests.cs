using DeviceCloud.Agent.Pc.Cli;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.State;
using Xunit;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>`stop`: the ordered stop the installer asks for before touching the binaries (agente-pc.md 11.1).</summary>
public sealed partial class BackgroundAgentTests
{
    private static async Task UntilStateAsync(Device device) =>
        await UntilAsync(async () => await device.TryClientStateAsync() is { } state && await DisposeTrueAsync(state), "the state");

    private static async Task<bool> DisposeTrueAsync(IAsyncDisposable state)
    {
        await state.DisposeAsync();
        return true;
    }

    [Fact]
    public async Task Stop_makes_the_background_process_end_and_waits_until_it_has()
    {
        using var device = new Device();
        var running = device.Agent().RunAsync(Ct);
        await UntilStateAsync(device);
        var cli = new Cli(device);

        var exit = await cli.RunAsync("stop");

        Assert.True(exit == CliExit.Ok, cli.All);
        Assert.Equal(BackgroundExit.Stopped, await running.WaitAsync(TimeSpan.FromSeconds(10)));
        await using var free = await device.Environment.TryAcquireInstanceLockAsync(Ct);
        Assert.NotNull(free);
    }

    [Fact]
    public async Task Stop_without_a_background_process_succeeds_and_queues_nothing()
    {
        using var device = new Device();
        var cli = new Cli(device);

        var exit = await cli.RunAsync("stop");

        Assert.True(exit == CliExit.Ok, cli.All);
        Assert.Contains("no está en marcha", cli.Out.ToString());
        Assert.Null(await device.TryClientStateAsync());
    }

    [Fact]
    public async Task Stop_exits_with_3_and_withdraws_the_command_when_the_process_does_not_end()
    {
        using var device = new Device();
        await using (await SqliteAgentStateStoreOwnerAsync(device))
        {
        }

        await using var held = await device.Environment.TryAcquireInstanceLockAsync(Ct);
        var cli = new Cli(device);
        cli.Context = cli.Context with { Options = cli.Context.Options with { StopTimeout = TimeSpan.FromMilliseconds(200) } };

        var exit = await cli.RunAsync("stop");

        Assert.True(exit == CliExit.Busy, cli.All);
        await using var state = await device.ClientStateAsync();
        Assert.Empty(await state.GetCommandsAsync(LocalCommandState.Queued, Ct));
        Assert.Single(await state.GetCommandsAsync(LocalCommandState.Cancelled, Ct));
    }

    [Fact]
    public async Task A_stop_left_by_an_earlier_process_does_not_stop_the_next_one()
    {
        using var device = new Device();
        var old = DateTimeOffset.UtcNow.AddHours(-1);
        var command = new LocalCommand(Guid.NewGuid(), LocalCommandKind.Stop, "{}", LocalCommandState.Queued, null, null, old, old, 1);
        await using (var owner = await SqliteAgentStateStoreOwnerAsync(device))
            await owner.AddCommandAsync(command, Ct);
        using var stop = new CancellationTokenSource();

        var running = device.Agent().RunAsync(stop.Token);

        await UntilAsync(async () =>
        {
            await using var state = await device.ClientStateAsync();
            return (await state.GetCommandAsync(command.Id, Ct))?.State == LocalCommandState.Cancelled;
        }, "the old command to be discarded");
        Assert.False(running.IsCompleted);
        await StopAsync(stop, running);
    }

    private static Task<DeviceCloud.Agent.Pc.State.Sqlite.SqliteAgentStateStore> SqliteAgentStateStoreOwnerAsync(Device device) =>
        DeviceCloud.Agent.Pc.State.Sqlite.SqliteAgentStateStore.OpenOwnerAsync(device.Paths.State, null, Ct);
}
