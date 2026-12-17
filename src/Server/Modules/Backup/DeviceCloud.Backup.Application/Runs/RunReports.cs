using System.Text.Json.Nodes;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>Builds the report of a finished Run from its <c>Stats</c> and its stored issues (backup.md 2.7); the same data always gives the same report.</summary>
public static class RunReports
{
    /// <summary>The codes <c>client_symlink_skipped</c> and <c>client_cloud_placeholder_skipped</c> are warnings (the agent skipped them on purpose); any other <c>client_*</c> is an error (local decision).</summary>
    public static IssueSeverity ClientSeverityOf(string code) =>
        code is "client_symlink_skipped" or "client_cloud_placeholder_skipped" ? IssueSeverity.Warning : IssueSeverity.Error;

    public static RunReportView Of(BackupRun run, IReadOnlyList<RunIssue> issues)
    {
        var stats = StatsOf(run);
        var total = stats.ErrorsByCode.Values.Sum() + (long)stats.WarningsByCode.Values.Sum();
        return new RunReportView(run.Id.Value, Snake(run.State.ToString()), stats,
            [.. issues.Select(i => new RunIssueView(i.RelativePath.Length == 0 ? i.SourceName : i.SourceName + "/" + i.RelativePath, i.Code, i.Severity == IssueSeverity.Error ? "error" : "warning"))],
            total > issues.Count);
    }

    public static RunStatsView StatsOf(BackupRun run)
    {
        int I(string name) => (int)run.Stat(name);
        return new RunStatsView(I("seen"), I("unchanged"), I("linked"), I("uploaded"), run.Stat("uploadedBytes"), run.Stat("linkedBytes"), I("deleted"), I("deletionPending"),
            I("deletionNotFound"), Map(run, "errorsByCode"), Map(run, "warningsByCode"), I("skippedChanging"), I("notUploaded"), I("lateCommits"));
    }

    public static BackupRunStatsSummary SummaryOf(BackupRun run)
    {
        var s = StatsOf(run);
        return new BackupRunStatsSummary(s.Seen, s.Unchanged, s.Linked, s.Uploaded, s.UploadedBytes, s.Deleted, s.ErrorsByCode.Values.Sum());
    }

    private static IReadOnlyDictionary<string, int> Map(BackupRun run, string name) =>
        JsonNode.Parse(run.Stats) is JsonObject o && o[name] is JsonObject m
            ? m.ToDictionary(p => p.Key, p => (int)(p.Value?.GetValue<long>() ?? 0), StringComparer.Ordinal)
            : new Dictionary<string, int>();

    private static string Snake(string pascal)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var c in pascal)
        {
            if (char.IsUpper(c) && sb.Length > 0) sb.Append('_');
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }
}
