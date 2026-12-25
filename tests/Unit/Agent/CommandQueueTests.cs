using System.Reflection;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Backup.V1;
using Xunit;

namespace DeviceCloud.Unit.Tests.Agent;

/// <summary>agente-pc.md 8.2: the commands that wait for the Jobs.</summary>
public sealed class CommandQueueTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(null)]
    [InlineData("Fotos")]
    public async Task A_first_answer_that_is_saved_while_a_run_now_is_read_does_not_end_it(string? name)
    {
        var store = DispatchProxy.Create<IAgentStateStore, FirstAnswerStore>();
        var fake = (FirstAnswerStore)store;
        fake.Command = new LocalCommand(
            Guid.NewGuid(), LocalCommandKind.RunNow, JsonSerializer.Serialize(new { job = name }, ProtocolJson.Options),
            LocalCommandState.Queued, null, null, Now, Now, 1);
        using var commands = new CommandQueue(store, TimeProvider.System, _ => { });
        await commands.AttachAsync(new JobScheduler(null!, store, null!, null!, null!, TimeProvider.System), null!, null!);

        await commands.PickUpAsync(CancellationToken.None);
        await commands.PickUpAsync(CancellationToken.None);

        Assert.Equal(LocalCommandState.Running, fake.Command.State);
    }

    /// <summary>The server's first answer (the Jobs and their ETag, in one transaction) lands right after the first of the two is read.</summary>
    public class FirstAnswerStore : DispatchProxy
    {
        private static readonly AgentJob Job = new(
            Guid.NewGuid(), "Fotos", 1, true, Guid.NewGuid(), default, null!, [], null, false);

        private bool _answered;

        public LocalCommand Command { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod!.Name)
            {
                case nameof(IAgentStateStore.GetJobCopiesAsync):
                    IReadOnlyList<JobCopy> copies = _answered
                        ? [new JobCopy(Job.Id, 1, true, JsonSerializer.Serialize(Job, ProtocolJson.Options), Now)]
                        : [];
                    _answered = true;
                    return Task.FromResult(copies);
                case nameof(IAgentStateStore.GetConfigAsync):
                    var tag = (string)args![0]! == AgentConfigKeys.JobsETag;
                    var value = tag && _answered ? "\"1\"" : null;
                    _answered |= tag;
                    return Task.FromResult(value);
                case nameof(IAgentStateStore.GetCommandsAsync):
                    return Task.FromResult<IReadOnlyList<LocalCommand>>(Command.State == (LocalCommandState)args![0]! ? [Command] : []);
                case nameof(IAgentStateStore.GetCommandAsync):
                    return Task.FromResult<LocalCommand?>(Command);
                case nameof(IAgentStateStore.UpdateCommandAsync):
                    Command = (LocalCommand)args![0]!;
                    return Task.FromResult(true);
                case nameof(IAgentStateStore.GetLatestRunAsync):
                    return Task.FromResult<LocalRun?>(null);
                case nameof(IAgentStateStore.SetConfigAsync):
                    return Task.CompletedTask;
                default:
                    throw new NotSupportedException(targetMethod.Name);
            }
        }
    }
}
