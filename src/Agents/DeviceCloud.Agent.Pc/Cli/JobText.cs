using System.Globalization;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Commands;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Cli;

/// <summary>The pauta and the last Run of a Job in words.</summary>
internal static class JobText
{
    private static readonly string[] Weekdays = ["domingo", "lunes", "martes", "miércoles", "jueves", "viernes", "sábado", "domingo"];

    public static string Schedule(string json)
    {
        AgentSchedule? schedule = null;
        try
        {
            schedule = JsonSerializer.Deserialize<AgentSchedule>(json, ProtocolJson.Options);
        }
        catch (JsonException)
        {
        }

        return schedule switch
        {
            { Kind: ScheduleKind.Interval, IntervalMinutes: > 0 and var minutes } => $"cada {minutes} min",
            { Kind: ScheduleKind.Cron, Cron: { } cron } when CronSchedule.TryParse(cron) is not null =>
                Words(cron) ?? $"según la expresión cron «{Text.Clean(cron)}»",
            _ => "no se entiende",
        };
    }

    public static string Run(RunStatusInfo run)
    {
        var phase = run.Phase switch
        {
            "Done" => "completada",
            "Cancelled" => "cancelada",
            "Failed" => "fallida",
            _ => "en curso",
        };
        var reason = run.EndReason switch
        {
            null or "cancelled" => null,
            "superseded" => "sustituida por otra",
            "interrupted" => "interrumpida",
            "plan_outdated" => "el plan había cambiado",
            var code => Text.Clean(code),
        };
        return reason is null ? phase : $"{phase} ({reason})";
    }

    // Only the usual shapes: a time of day, every day, on some days of the week or one day of the month.
    private static string? Words(string cron)
    {
        var fields = cron.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (Number(fields[0]) is not { } minute || Number(fields[1]) is not { } hour || fields[3] != "*")
            return null;
        var at = $"a las {hour:00}:{minute:00}";
        return (fields[2], fields[4]) switch
        {
            ("*", "*") => $"cada día {at}",
            ("*", var week) when Days(week) is { } days => $"{at} {days}",
            (var day, "*") when Number(day) is { } number => $"{at} el día {number} de cada mes",
            _ => null,
        };
    }

    private static string? Days(string field)
    {
        var range = field.Split('-');
        if (range.Length == 2 && Number(range[0]) is { } from && Number(range[1]) is { } to)
            return $"de {Weekdays[from]} a {Weekdays[to]}";

        List<string> names = [];
        foreach (var part in field.Split(','))
        {
            if (Number(part) is not { } day)
                return null;
            var name = Weekdays[day];
            names.Add(day is 0 or 6 or 7 ? name + "s" : name);
        }

        return names.Count == 1 ? $"los {names[0]}" : $"los {string.Join(", ", names.SkipLast(1))} y {names[^1]}";
    }

    private static int? Number(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
}
