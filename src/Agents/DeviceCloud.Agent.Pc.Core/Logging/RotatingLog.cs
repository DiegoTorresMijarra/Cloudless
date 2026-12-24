using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Core.Logging;

/// <summary>
/// The log files (agente-pc.md 15): <c>agent-yyyyMMdd[.N].log</c> (UTC), a new one each day or when the size is
/// reached, and never more than <see cref="MaxFiles"/>. Only files with exactly those names are deleted.
/// </summary>
public sealed partial class RotatingLog(ILogFolder folder, long maxFileBytes = RotatingLog.MaxFileBytes, int maxFiles = RotatingLog.MaxFiles)
{
    public const long MaxFileBytes = 10 * 1024 * 1024;
    public const int MaxFiles = 7;

    public static string Format(LogEntry entry)
    {
        var level = entry.Severity switch
        {
            LogSeverity.Debug => "DBG",
            LogSeverity.Information => "INF",
            LogSeverity.Warning => "WRN",
            _ => "ERR",
        };
        var at = entry.At.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        return $"{at} {level} {entry.Source}: {entry.Text}";
    }

    public void Write(LogEntry entry)
    {
        var line = Encoding.UTF8.GetBytes(Format(entry) + "\n");
        var date = entry.At.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var own = Own();
        var current = own.LastOrDefault(f => f.Date == date);
        if (current.Name is not null && (current.Size == 0 || current.Size + line.Length <= maxFileBytes))
        {
            folder.Append(current.Name, line);
            return;
        }

        // Room is made before the new file exists, so there are never more than the limit.
        foreach (var old in own.Take(Math.Max(0, own.Count - maxFiles + 1)))
            folder.Delete(old.Name);

        var suffix = current.Name is null ? "" : string.Create(CultureInfo.InvariantCulture, $".{current.Index + 1}");
        folder.Append($"agent-{date}{suffix}.log", line);
    }

    // Oldest first.
    private List<(string Name, string Date, int Index, long Size)> Own() =>
    [
        .. folder.List()
            .Select(file => (File: file, Match: Name().Match(file.Name)))
            .Where(x => x.Match.Success)
            .Select(x => (x.File.Name, Date: x.Match.Groups[1].Value,
                Index: x.Match.Groups[2].Success ? int.Parse(x.Match.Groups[2].Value, CultureInfo.InvariantCulture) : 0,
                x.File.Size))
            .OrderBy(f => f.Date, StringComparer.Ordinal)
            .ThenBy(f => f.Index),
    ];

    [GeneratedRegex(@"\Aagent-([0-9]{8})(?:\.([0-9]{1,9}))?\.log\z")]
    private static partial Regex Name();
}
