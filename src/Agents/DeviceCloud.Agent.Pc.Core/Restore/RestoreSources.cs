using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Restore;

/// <summary>A source of a configured Job of the restored DeviceRoot.</summary>
internal sealed record RestoreSource(Guid JobId, string Name, LocalPath ClientPath)
{
    public static async Task<IReadOnlyList<RestoreSource>> LoadAsync(IAgentStateStore state, Guid rootNodeId, CancellationToken ct)
    {
        var sources = new List<RestoreSource>();
        foreach (var copy in await state.GetJobCopiesAsync(ct).ConfigureAwait(false))
        {
            AgentJob? job;
            try
            {
                job = JsonSerializer.Deserialize<AgentJob>(copy.Json, ProtocolJson.Options);
            }
            catch (JsonException)
            {
                continue;
            }

            if (job is null || job.DeviceRootNodeId != rootNodeId)
                continue;

            foreach (var source in job.Sources)
            {
                try
                {
                    sources.Add(new RestoreSource(job.Id, source.Name, new LocalPath(source.ClientPath)));
                }
                catch (ArgumentException)
                {
                    // Not a path of this kind of system: nothing can be restored there.
                }
            }
        }

        return sources;
    }
}
