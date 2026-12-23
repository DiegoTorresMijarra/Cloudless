using System.Text;
using DeviceCloud.Backup.Domain;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>Maps a Run to what the adapters see.</summary>
public static class RunViews
{
    public static RunView Of(BackupRun run, bool resumed, bool created) => new(run.Id.Value, run.JobId.Value, Snake(run.State.ToString()),
        run.PlanPhase == PlanPhase.Done ? null : Snake(run.PlanPhase.ToString()), run.JobRevision, run.StartedAt, 0, 0, resumed, created, run.EndReason, run.FinishedAt);

    internal static string Snake(string pascal)
    {
        var sb = new StringBuilder();
        foreach (var c in pascal)
        {
            if (char.IsUpper(c) && sb.Length > 0) sb.Append('_');
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }
}
