using System.Globalization;

namespace DeviceCloud.Agent.Pc.Cli;

internal static class Text
{
    /// <summary>Server texts and file names are printed without control or direction characters.</summary>
    public static string Clean(string? value) =>
        string.Concat((value ?? "").Select(c =>
            char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format ? '?' : c));

    public static string When(DateTimeOffset? at) =>
        at is { } when_ ? when_.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "sin dato";
}
