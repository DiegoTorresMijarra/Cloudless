using System.Reflection;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.Platform.Linux;
using Xunit;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>Issue 0201: a failure that is not the cancellation itself, thrown once the stop has been asked for.</summary>
public sealed partial class BackgroundAgentTests
{
    [Fact]
    public async Task A_failure_after_the_stop_was_asked_is_noted_and_the_agent_still_ends_as_stopped()
    {
        using var device = new Device();
        using var server = new Silent();
        await new LinuxCredentialStore(device.Paths.Config).SaveAsync(new StoredCredential(
            "refresh", Guid.NewGuid(), [server.Url.ToString()], new string('0', 64), device.Environment.MachineId,
            DateTimeOffset.UtcNow), Ct);
        using var stop = new CancellationTokenSource();
        var agent = device.Agent(replace: services => services with
        {
            ReadServerCa = _ =>
            {
                stop.Cancel();
                throw new InvalidOperationException("ca.pem cannot be read");
            },
        });

        var exit = await agent.RunAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(BackgroundExit.Stopped, exit);
        Assert.True(device.Logged("ca.pem cannot be read"), string.Join('\n', device.Log));
        await using var state = await device.ClientStateAsync();
        Assert.Contains(await state.GetStatusNotesAsync(Ct), n => n.Key == "caCertificate");
    }

    [Fact]
    public async Task A_failed_refresh_during_the_stop_does_not_break_the_end_of_the_connection()
    {
        using var device = new Device();
        using var server = new Silent();
        await device.SaveCredentialAsync(server.Url, "refresh", Guid.NewGuid());
        using var stop = new CancellationTokenSource();
        var agent = device.Agent(replace: services => services with
        {
            OpenState = async ct =>
            {
                var state = await services.OpenState(ct);
                var now = DateTimeOffset.UtcNow;
                await state.AddCommandAsync(new LocalCommand(Guid.NewGuid(), LocalCommandKind.Refresh, "{}",
                    LocalCommandState.Queued, null, null, now, now, System.Environment.ProcessId), ct);
                return StopOnRefreshAnswer.Wrap(state, stop);
            },
        });

        var exit = await agent.RunAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(BackgroundExit.Stopped, exit);
        Assert.True(device.Logged("No se pudieron pedir los Jobs"), string.Join('\n', device.Log));
        // The failure stays in the refresh loop: the rest of the connection is closed in order.
        Assert.False(device.Logged("Error inesperado"), string.Join('\n', device.Log));
    }

    /// <summary>Asks for the stop and fails when the answer of a refresh command is written.</summary>
    public class StopOnRefreshAnswer : DispatchProxy
    {
        private IAgentStateStore _inner = null!;
        private CancellationTokenSource _stop = null!;

        public static IAgentStateStore Wrap(IAgentStateStore inner, CancellationTokenSource stop)
        {
            var proxy = Create<IAgentStateStore, StopOnRefreshAnswer>();
            var self = (StopOnRefreshAnswer)(object)proxy;
            (self._inner, self._stop) = (inner, stop);
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (args is [LocalCommand { Kind: LocalCommandKind.Refresh }, ..] && targetMethod!.Name == "UpdateCommandAsync")
            {
                _stop.Cancel();
                throw new InvalidOperationException("the state cannot be written");
            }

            // DisposeAsync comes from the base interface: the method is invoked as declared.
            return targetMethod!.Invoke(_inner, BindingFlags.DoNotWrapExceptions, null, args, null);
        }
    }
}
