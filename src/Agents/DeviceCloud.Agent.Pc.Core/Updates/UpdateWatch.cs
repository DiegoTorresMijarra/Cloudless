using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;

namespace DeviceCloud.Agent.Pc.Core.Updates;

/// <summary>Looks at the catalogue of the agent packages (agente-pc.md 10). It never downloads anything.</summary>
public sealed class UpdateWatch(IAgentStateStore store, TimeProvider time, string currentVersion, TimeSpan interval, Action<string> log)
{
    public const string NoteKey = "updateAvailable";

    // Skeleton: the dependencies are only held until the behaviour is written.
    internal object[] Dependencies => [store, time, currentVersion, interval, log];

    /// <summary>One look at the catalogue. A failure only goes to the log.</summary>
    public Task CheckAsync(IAgentReleaseClient releases, CancellationToken ct) => Task.CompletedTask;

    /// <summary>Looks when it starts and every interval, until cancelled. It never throws.</summary>
    public Task WatchAsync(IAgentReleaseClient releases, CancellationToken ct) => Task.CompletedTask;

    /// <summary>
    /// The protocol of this agent was refused: only the catalogue is asked, every interval. Null when it is worth connecting again, or
    /// when the device is not linked as it was.
    /// </summary>
    public Task<PollResult?> AwaitSupportAsync(
        IAgentReleaseClient releases, Func<CancellationToken, Task<bool>> sameLink, TimeSpan linkPoll, CancellationToken ct) =>
        Task.FromResult<PollResult?>(PollResult.ProtocolUnsupported);
}
