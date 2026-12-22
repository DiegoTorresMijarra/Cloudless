using DeviceCloud.Settings.Application.Ports;
using DeviceCloud.Settings.Contracts;
using DeviceCloud.Settings.Domain;

namespace DeviceCloud.Settings.Application;

/// <summary>The values in force and why some stored values are not used (key to reason).</summary>
public sealed record EvaluatedSettings(IReadOnlyDictionary<string, string> Values, IReadOnlyDictionary<string, string> Invalid);

/// <summary>Turns the stored rows into the values in force (settings.md 7.1, step 6).</summary>
public static class SettingsEvaluation
{
    /// <summary>
    /// A stored value that is not valid reads as the default. So do all the settings of a broken rule (user decision of 2026-12-22).
    /// </summary>
    public static EvaluatedSettings Evaluate(SettingCatalog catalog, IReadOnlyDictionary<string, SettingRecord> records)
    {
        var invalid = new Dictionary<string, string>(StringComparer.Ordinal);
        var values = Resolve(catalog, records, invalid);
        var fallenBack = new HashSet<string>(StringComparer.Ordinal);
        bool changed;
        do
        {
            // Falling back to the defaults may break another rule, hence the loop; it ends because the set only grows.
            changed = false;
            foreach (var violation in Check(catalog, values))
            {
                foreach (var key in violation.Keys)
                {
                    if (catalog.Find(key) is not { } entry || !fallenBack.Add(key))
                        continue;
                    values[key] = entry.DefaultJson;
                    invalid.TryAdd(key, $"rule {violation.Rule}: {violation.Message}");
                    changed = true;
                }
            }
        }
        while (changed);

        return new(values, invalid);
    }

    /// <summary>Each value on its own, without the rules between settings. Rows outside the catalog are ignored.</summary>
    public static Dictionary<string, string> Resolve(
        SettingCatalog catalog, IReadOnlyDictionary<string, SettingRecord> records, IDictionary<string, string>? invalid = null)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in catalog.Entries)
        {
            values[entry.Key] = entry.DefaultJson;
            if (!records.TryGetValue(entry.Key, out var record))
                continue;
            if (SettingValue.Validate(entry.Schema, record.ValueJson) is [var error, ..])
                invalid?.TryAdd(entry.Key, $"{error.Rule}: {error.Message}");
            else
                values[entry.Key] = SettingValue.Canonicalize(entry.Schema, record.ValueJson);
        }

        return values;
    }

    public static IReadOnlyList<SettingRuleViolation> Check(SettingCatalog catalog, IReadOnlyDictionary<string, string> values)
    {
        var proposed = new ValuesSnapshot(values);
        return [.. catalog.Rules.SelectMany(r => r.Check(proposed))];
    }

    private sealed class ValuesSnapshot(IReadOnlyDictionary<string, string> values) : ISettingsSnapshot
    {
        public long Revision => 0;

        public string GetJson(string key) => values[key];
    }
}
